using System.Text.Json;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.Upgrade.v8Tov9.IndexMigration;

internal enum AssetsConflictKind
{
    InvalidEncoding,
    InvalidJson,
    DifferentContent,
}

internal sealed record AssetsConflict(AssetsConflictKind Kind);

/// <summary>
/// Main class for Index.cshtml migration
/// </summary>
internal sealed class IndexCshtmlMigrator
{
    private readonly UpgradeApp _app;
    private readonly AppPath _indexCshtmlPath;
    private readonly AppPath _configOutputPath;

    public IndexCshtmlMigrator(UpgradeApp app)
    {
        _app = app;
        _indexCshtmlPath = app.InApp(AppPaths.ProjectRelative(AppPaths.Index));
        _configOutputPath = app.InApp(AppPaths.ProjectRelative(AppPaths.Assets));
    }

    internal static Task<MigrationResult> Plan(UpgradeApp app, CancellationToken cancellationToken) =>
        new IndexCshtmlMigrator(app).Plan(cancellationToken);

    // Run the same collision and markup checks without applying the proposed assets or
    // claiming their success. Only a conversion that needs intervention is actionable here.
    internal static async Task<IReadOnlyList<UpgradeFinding>> InspectSource(UpgradeApp files, CancellationToken token)
    {
        var plan = await Plan(files, token);
        return
        [
            .. plan
                .Findings.Where(f => f.RequiresManualWork)
                .Select(f =>
                    f with
                    {
                        Message = f.Code switch
                        {
                            "assets.reviewIndex" =>
                                $"Review {AppPaths.Index}. The browser assets cannot be migrated automatically.",
                            _ => f.Message,
                        },
                    }
                ),
        ];
    }

    /// <summary>Check every output before retiring the exact index revision we parsed.</summary>
    public async Task<MigrationResult> Plan(CancellationToken cancellationToken)
    {
        var indexFile = await _app.Read(_indexCshtmlPath, cancellationToken);
        if (indexFile is null)
            return new MigrationResult(
                findings: [UpgradeFinding.Skip("assets.noIndex", "No Index.cshtml found", [IndexFile])]
            );

        if (!indexFile.TryDecodeUtf8(out var decoded))
        {
            return Review(
                "Kept Index.cshtml because it could not be read as UTF-8. Check its encoding and rerun the upgrade."
            );
        }
        var text = decoded.Text;

        var directives = IndexFileParser.Directives(text).ToList();
        if (directives.Count > 0)
            return Review(
                "Keeping Index.cshtml due to Razor directives (@if/@else, @Html., @{ } cannot be migrated "
                    + "to a static config file):"
                    + string.Concat(directives.Select(RazorContext)),
                [.. directives.Select(directive => UpgradeEvidence.File(AppPaths.Index, directive.Line)).Distinct()]
            );

        using var document = await IndexFileParser.Parse(text, cancellationToken);
        if (document is null)
            return new MigrationResult(
                findings:
                [
                    UpgradeFinding.Failed(
                        "assets.parseFailed",
                        "Failed to parse Index.cshtml, document is null",
                        [IndexFile]
                    ),
                ]
            );

        var categorizationResult = ElementCategorizer.Categorize(document);
        if (categorizationResult.HasUnexpectedElements)
            return Review(
                "Keeping Index.cshtml due to unexpected elements (please review it manually and delete it if you want the auto-generated one)"
            );

        // A partial framework pair indicates a broken template. Both files may be absent.
        var assets = categorizationResult.FrameworkAssets;
        var hasScript = (assets & FrameworkAssets.Scripts) != 0;
        var hasStylesheet = (assets & FrameworkAssets.Stylesheets) != 0;
        if (hasScript != hasStylesheet)
            return Review(
                hasScript
                    ? "Keeping Index.cshtml: Framework JS (altinn-app-frontend.js) found but framework CSS (altinn-app-frontend.css) is missing - partial template detected"
                    : "Keeping Index.cshtml: Framework CSS (altinn-app-frontend.css) found but framework JS (altinn-app-frontend.js) is missing - partial template detected"
            );

        var findings = new List<UpgradeFinding>();
        var edits = new List<WorkspaceEdit>();
        var orgApp = await ReadOrgAndAppFromMetadata(cancellationToken);
        var config = new AssetsConfigGenerator(categorizationResult, orgApp?.Org, orgApp?.App).Generate();
        if (config.HasContent)
        {
            if (_app.DirectoryExists(_configOutputPath))
                return ConflictingAssets();
            if (await _app.Read(_configOutputPath, cancellationToken) is { } existingFile)
            {
                if (AssetsConfigGenerator.CheckExisting(existingFile.Bytes.ToArray(), config) is not null)
                    return ConflictingAssets();
                findings.Add(
                    UpgradeFinding.Skip("assets.matchingConfig", "Kept the matching assets.json", [AssetsFile])
                );
            }
            else
            {
                edits.Add(_app.Create(_configOutputPath, AssetsConfigGenerator.Serialize(config)));
                findings.Add(
                    UpgradeFinding.Changed(
                        "assets.generatedConfig",
                        $"Generated assets.json with {config.Stylesheets.Count + config.Scripts.Count} external URL(s)",
                        [AssetsFile]
                    )
                );
            }
        }

        var extractor = new InlineContentExtractor(_app, categorizationResult);
        AddExtractions("assets.extractedStyles", "CSS", extractor.Styles());
        AddExtractions("assets.extractedScripts", "JS", extractor.Scripts());
        edits.Add(indexFile.Delete());
        findings.Add(UpgradeFinding.Changed("assets.removedIndex", "Deleted Index.cshtml", [IndexFile]));
        if (indexFile.Path.Parent is { } home && home.Parent is { } views)
        {
            edits.Add(_app.DeleteDirectory(home));
            edits.Add(_app.DeleteDirectory(views));
        }
        return new MigrationResult(findings, edits);

        void AddExtractions(string code, string language, IReadOnlyList<InlineExtraction> extracted)
        {
            if (extracted.Count == 0)
                return;
            edits.AddRange(extracted.Select(item => item.Edit));
            var path = extracted[0].RelativePath;
            findings.Add(
                UpgradeFinding.Changed(
                    code,
                    $"Extracted {extracted.Count} inline {language} block(s) to /{path.Directory}/",
                    [.. extracted.Select(item => UpgradeEvidence.File(item.RelativePath))]
                )
            );
        }
    }

    private static UpgradeEvidence IndexFile => UpgradeEvidence.File(AppPaths.Index);
    private static UpgradeEvidence AssetsFile => UpgradeEvidence.File(AppPaths.Assets);

    private static MigrationResult Review(string message, UpgradeEvidence[]? evidence = null) =>
        new(findings: [UpgradeFinding.Manual("assets.reviewIndex", message, evidence ?? [IndexFile])]);

    private static string RazorContext(RazorDirective directive)
    {
        var context = directive
            .Context.Replace("\n", " ", StringComparison.Ordinal)
            .Replace("\r", "", StringComparison.Ordinal)
            .Trim();
        var token = directive.Kind == RazorKind.CodeBlock ? "@{ (code block)" : directive.Token;
        return $"\n- {token} at: {context}";
    }

    private static MigrationResult ConflictingAssets() =>
        new(
            findings:
            [
                UpgradeFinding.Manual(
                    "assets.conflict",
                    $"Kept Index.cshtml and the existing {AppPaths.Assets}. Reconcile the external stylesheets and scripts in both files before removing the index.",
                    [IndexFile, AssetsFile]
                ),
            ]
        );

    /// <summary>
    /// Reads org and app values from applicationmetadata.json
    /// </summary>
    /// <returns>Tuple of (org, app) or null if not found</returns>
    private async Task<(string Org, string App)?> ReadOrgAndAppFromMetadata(CancellationToken cancellationToken)
    {
        var metadataFile = await _app.Read(_app.InApp(AppPaths.ProjectRelative(AppPaths.Metadata)), cancellationToken);
        if (metadataFile is null)
        {
            return null;
        }

        using var reader = new StreamReader(new MemoryStream(metadataFile.Bytes.ToArray(), writable: false));
        var json = await reader.ReadToEndAsync(cancellationToken);
        using var doc = JsonDocument.Parse(json, AppJsonOptions.Document);

        if (doc.RootElement.TryGetProperty("id", out var idElement))
        {
            var id = idElement.GetString();
            if (!string.IsNullOrEmpty(id))
            {
                var parts = id.Split('/', 2);
                if (parts.Length == 2)
                {
                    return (parts[0], parts[1]);
                }
            }
        }

        return null;
    }
}
