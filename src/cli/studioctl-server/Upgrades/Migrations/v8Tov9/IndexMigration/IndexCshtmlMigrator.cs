using System.Text;
using System.Text.Json;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.Upgrade.v8Tov9.IndexMigration;

internal enum AssetsConflictKind
{
    Directory,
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
    private readonly string _projectFolder;
    private readonly string _indexCshtmlPath;
    private readonly string _configOutputPath;

    public IndexCshtmlMigrator(string projectFolder)
    {
        _projectFolder = projectFolder;
        _indexCshtmlPath = Path.Combine(projectFolder, AppPaths.Index);
        _configOutputPath = Path.Combine(projectFolder, AppPaths.Assets);
    }

    // Run the same collision and markup checks without applying the proposed assets or
    // claiming their success. Only a conversion that needs intervention is actionable here.
    internal static async Task<IReadOnlyList<UpgradeFinding>> InspectSource(UpgradeApp files, CancellationToken token)
    {
        var plan = await new IndexCshtmlMigrator(files.Root).Plan(token);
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
                            "assets.conflict" =>
                                $"Reconcile the browser assets {Path.GetFileName(AppPaths.Assets)} {f.Message}",
                            _ => f.Message,
                        },
                    }
                ),
        ];
    }

    /// <summary>Check every output before retiring the exact index revision we parsed.</summary>
    public async Task<MigrationResult> Plan(CancellationToken cancellationToken)
    {
        if (!File.Exists(_indexCshtmlPath))
            return new MigrationResult(
                findings: [UpgradeFinding.Skip("assets.noIndex", "No Index.cshtml found", [IndexFile])]
            );

        var source = await File.ReadAllBytesAsync(_indexCshtmlPath, cancellationToken);
        string text;
        try
        {
            text = Utf8TextFile.Decode(source).Text;
        }
        catch (DecoderFallbackException)
        {
            return Review(
                "Kept Index.cshtml because it could not be read as UTF-8. Check its encoding and rerun the upgrade."
            );
        }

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
        if (categorizationResult.UnexpectedElements.Count > 0)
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
        var edits = new List<DocumentEdit>();
        var orgApp = await ReadOrgAndAppFromMetadata(cancellationToken);
        var config = new AssetsConfigGenerator(categorizationResult, orgApp?.Org, orgApp?.App).Generate();
        if (config.HasContent)
        {
            if (Directory.Exists(_configOutputPath))
                return ConflictingAssets();
            if (File.Exists(_configOutputPath))
            {
                var existing = await File.ReadAllBytesAsync(_configOutputPath, cancellationToken);
                if (AssetsConfigGenerator.CheckExisting(existing, config) is not null)
                    return ConflictingAssets();
                findings.Add(
                    UpgradeFinding.Skip("assets.matchingConfig", "Kept the matching assets.json", [AssetsFile])
                );
            }
            else
            {
                edits.Add(new DocumentEdit(_configOutputPath, null, AssetsConfigGenerator.Serialize(config)));
                findings.Add(
                    UpgradeFinding.Changed(
                        "assets.generatedConfig",
                        $"Generated assets.json with {config.Stylesheets.Count + config.Scripts.Count} external URL(s)",
                        [AssetsFile]
                    )
                );
            }
        }

        var extractor = new InlineContentExtractor(_projectFolder, categorizationResult);
        AddExtractions("assets.extractedStyles", "CSS", extractor.Styles());
        AddExtractions("assets.extractedScripts", "JS", extractor.Scripts());
        edits.Add(new DocumentEdit(_indexCshtmlPath, source, null));
        findings.Add(UpgradeFinding.Changed("assets.removedIndex", "Deleted Index.cshtml", [IndexFile]));
        var home = Directory.GetParent(_indexCshtmlPath);
        return new MigrationResult(
            findings,
            edits,
            retirements: home?.Parent is { } views ? [new(home.FullName), new(views.FullName)] : []
        );

        void AddExtractions(string code, string language, IReadOnlyList<InlineExtraction> extracted)
        {
            if (extracted.Count == 0)
                return;
            edits.AddRange(extracted.Select(item => item.Edit));
            var path = extracted[0].RelativePath;
            findings.Add(
                UpgradeFinding.Changed(
                    code,
                    $"Extracted {extracted.Count} inline {language} block(s) to /{path[..path.LastIndexOf('/')]}/",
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
        var metadataPath = Path.Combine(_projectFolder, AppPaths.Metadata);
        if (!File.Exists(metadataPath))
        {
            return null;
        }

        var json = await File.ReadAllTextAsync(metadataPath, cancellationToken);
        using var doc = JsonDocument.Parse(json, AppFileJson.Document);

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
