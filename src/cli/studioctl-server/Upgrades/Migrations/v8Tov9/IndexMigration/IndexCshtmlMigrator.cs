using System.Text;
using System.Text.Json;
using Altinn.Studio.Common.Domain;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.Upgrade.v8Tov9.IndexMigration;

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
    internal static async Task<IReadOnlyList<UpgradeFinding>> InspectSource(AppFiles files, CancellationToken token)
    {
        var plan = await new IndexCshtmlMigrator(files.Root).Plan(token);
        return
        [
            .. plan
                .Findings.Where(f => f.RequiresManualWork)
                .Select(f => f with { Disposition = UpgradeDisposition.Blocked }),
        ];
    }

    /// <summary>Check every output before retiring the exact index revision we parsed.</summary>
    public async Task<MigrationResult> Plan(CancellationToken cancellationToken)
    {
        if (!File.Exists(_indexCshtmlPath))
            return new MigrationResult(findings: [UpgradeFinding.Skip("assets.noIndex", evidence: [IndexFile])]);

        var source = await File.ReadAllBytesAsync(_indexCshtmlPath, cancellationToken);
        string text;
        try
        {
            text = Utf8TextFile.Decode(source).Text;
        }
        catch (DecoderFallbackException error)
        {
            return Review(new IndexIssue.InvalidEncoding(error.Index));
        }

        ValueList<RazorDirective> directives = [.. IndexFileParser.Directives(text)];
        if (directives.Count > 0)
            return Review(new IndexIssue.Razor(directives));

        using var document = await IndexFileParser.Parse(text, cancellationToken);
        if (document is null)
            return new MigrationResult(findings: [UpgradeFinding.Failed("assets.parseFailed", evidence: [IndexFile])]);

        var categorizationResult = ElementCategorizer.Categorize(document);
        if (categorizationResult.UnexpectedElements.Count > 0)
            return Review(new IndexIssue.UnexpectedMarkup([.. categorizationResult.UnexpectedElements]));

        // A partial framework pair indicates a broken template. Both files may be absent.
        var assets = categorizationResult.FrameworkAssets;
        var hasScript = (assets & FrameworkAssets.Scripts) != 0;
        var hasStylesheet = (assets & FrameworkAssets.Stylesheets) != 0;
        if (hasScript != hasStylesheet)
            return Review(new IndexIssue.IncompleteTemplate(assets));

        var findings = new List<UpgradeFinding>();
        var edits = new List<DocumentEdit>();
        var orgApp = await ReadOrgAndAppFromMetadata(cancellationToken);
        var config = new AssetsConfigGenerator(categorizationResult, orgApp?.Org, orgApp?.App).Generate();
        if (config.HasContent)
        {
            if (Directory.Exists(_configOutputPath))
                return ConflictingAssets(new AssetsConflict(AssetsConflictKind.Directory));
            if (File.Exists(_configOutputPath))
            {
                var existing = await File.ReadAllBytesAsync(_configOutputPath, cancellationToken);
                if (AssetsConfigGenerator.CheckExisting(existing, config) is { } conflict)
                    return ConflictingAssets(conflict);
                findings.Add(UpgradeFinding.Skip("assets.matchingConfig", evidence: [AssetsFile]));
            }
            else
            {
                edits.Add(new DocumentEdit(_configOutputPath, null, AssetsConfigGenerator.Serialize(config)));
                findings.Add(
                    UpgradeFinding.Changed(
                        "assets.generatedConfig",
                        new ExternalAssets(config.Stylesheets.Count, config.Scripts.Count),
                        evidence: [AssetsFile]
                    )
                );
            }
        }

        var extractor = new InlineContentExtractor(_projectFolder, categorizationResult);
        AddExtractions("assets.extractedStyles", extractor.Styles());
        AddExtractions("assets.extractedScripts", extractor.Scripts());
        edits.Add(new DocumentEdit(_indexCshtmlPath, source, null));
        findings.Add(UpgradeFinding.Changed("assets.removedIndex", evidence: [IndexFile]));
        var result = new MigrationResult(findings: findings);
        var home = Directory.GetParent(_indexCshtmlPath);
        return home?.Parent is { } views
            ? result.WithEdits(edits, retireIfEmpty: [home.FullName, views.FullName])
            : result.WithEdits(edits);

        void AddExtractions(string code, IReadOnlyList<InlineExtraction> extracted)
        {
            if (extracted.Count == 0)
                return;
            edits.AddRange(extracted.Select(item => item.Edit));
            var details = new ExtractedAssets([.. extracted.Select(item => item.Asset)]);
            findings.Add(
                UpgradeFinding.Changed(
                    code,
                    details,
                    evidence: [.. details.Files.Select(file => UpgradeEvidence.File(file.Path))]
                )
            );
        }
    }

    private static UpgradeEvidence IndexFile => UpgradeEvidence.File(AppPaths.Index);
    private static UpgradeEvidence AssetsFile => UpgradeEvidence.File(AppPaths.Assets);

    private static MigrationResult Review(IndexIssue issue)
    {
        UpgradeEvidence[] evidence = issue is IndexIssue.Razor razor
            ? [.. razor.Directives.Select(directive => UpgradeEvidence.File(AppPaths.Index, directive.Line)).Distinct()]
            : [IndexFile];
        return new MigrationResult(findings: [UpgradeFinding.Manual("assets.reviewIndex", issue, evidence: evidence)]);
    }

    private static MigrationResult ConflictingAssets(AssetsConflict conflict) =>
        new(
            findings:
            [
                UpgradeFinding.Decision(
                    "v9.assets.conflict",
                    "assets",
                    "reconcileAssets",
                    UpgradeSeverity.Manual,
                    UpgradeDisposition.Manual,
                    [IndexFile, AssetsFile]
                ) with
                {
                    Subject = Path.GetFileName(AppPaths.Assets),
                    Detail = conflict,
                },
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
