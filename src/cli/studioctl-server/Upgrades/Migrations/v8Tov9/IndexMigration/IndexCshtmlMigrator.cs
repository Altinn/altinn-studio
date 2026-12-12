using System.Text;
using System.Text.Json;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.StudioctlServer.Upgrades.Migrations.v8Tov9.IndexMigration;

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
        if (!plan.RequiresManualFollowUp)
            return [];
        if (plan.Findings.Count > 0)
            return [.. plan.Findings.Select(f => f with { Disposition = UpgradeDisposition.Blocked })];
        return
        [
            UpgradeFinding.Decision(
                "assets.reviewIndex",
                "assets",
                "reviewIndex",
                UpgradeSeverity.Manual,
                UpgradeDisposition.Blocked,
                [new UpgradeEvidence(AppPaths.Index, 0, "")]
            ),
        ];
    }

    /// <summary>Check every output before retiring the exact index revision we parsed.</summary>
    public async Task<MigrationResult> Plan(CancellationToken cancellationToken)
    {
        var log = new MigrationLog();
        if (!File.Exists(_indexCshtmlPath))
        {
            log.Skip("No Index.cshtml found");
            return log.Result;
        }

        var source = await File.ReadAllBytesAsync(_indexCshtmlPath, cancellationToken);
        string text;
        try
        {
            text = Utf8TextFile.Decode(source).Text;
        }
        catch (DecoderFallbackException)
        {
            log.Todo(
                "Kept Index.cshtml because it could not be read as UTF-8. Check its encoding and rerun the upgrade."
            );
            return log.Result;
        }
        var parser = new IndexFileParser(text);
        await parser.Parse();

        // Check for Razor directives FIRST - these block migration
        if (parser.HasRazorDirectives)
        {
            // One message, not one per directive: the renderer keeps the line breaks and aligns the
            // continuation lines under the first.
            log.Todo(
                "Keeping Index.cshtml due to Razor directives (@if/@else, @Html., @{ } cannot be migrated "
                    + "to a static config file):"
                    + string.Concat(parser.DetectedRazorDirectives.Select(directive => $"\n- {directive}"))
            );
            return log.Result;
        }

        var document = parser.GetDocument();
        if (document == null)
        {
            log.Failed("Failed to parse Index.cshtml, document is null");
            return log.Result;
        }

        var categorizer = new ElementCategorizer();
        var categorizationResult = categorizer.Categorize(document);

        if (!categorizationResult.IsSafeToMigrate)
        {
            log.Todo(
                "Keeping Index.cshtml due to unexpected elements (please review it manually and delete it if you want the auto-generated one)"
            );
            return log.Result;
        }

        var frameworkValidationError = ValidateFrameworkFileConsistency(categorizationResult);
        if (frameworkValidationError != null)
        {
            log.Todo($"Keeping Index.cshtml: {frameworkValidationError}");
            return log.Result;
        }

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
                if (!AssetsConfigGenerator.Matches(existing, config))
                    return ConflictingAssets();
                log.Skip("Kept the matching assets.json");
            }
            else
            {
                edits.Add(new DocumentEdit(_configOutputPath, null, AssetsConfigGenerator.Serialize(config)));
                var urlCount = config.Stylesheets.Count + config.Scripts.Count;
                log.Ok($"Generated assets.json with {urlCount} external URL(s)");
            }
        }

        var extractor = new InlineContentExtractor(_projectFolder, categorizationResult);
        var styles = extractor.Styles();
        var scripts = extractor.Scripts();
        if (styles.Count > 0)
            log.Ok($"Extracted {styles.Count} inline CSS block(s) to /App/wwwroot/custom-css/");
        if (scripts.Count > 0)
            log.Ok($"Extracted {scripts.Count} inline JS block(s) to /App/wwwroot/custom-js/");
        edits.AddRange(styles);
        edits.AddRange(scripts);
        edits.Add(new DocumentEdit(_indexCshtmlPath, source, null));
        log.Ok("Deleted Index.cshtml");
        var home = Directory.GetParent(_indexCshtmlPath);
        return home?.Parent is { } views
            ? log.Result.WithEdits(edits, retireIfEmpty: [home.FullName, views.FullName])
            : log.Result.WithEdits(edits);
    }

    private static MigrationResult ConflictingAssets()
    {
        const string guidance =
            "Kept Index.cshtml and the existing App/config/assets.json. Reconcile the external stylesheets and scripts in both files before removing the index.";
        return new MigrationResult(
            [new(guidance, UpgradeMessageStatus.Todo)],
            findings:
            [
                new UpgradeFinding(
                    "v9.assets.conflict",
                    "Browser assets",
                    "reconcileAssets",
                    "assets.json",
                    UpgradeSeverity.Manual,
                    "Reconcile the browser assets",
                    guidance,
                    [new UpgradeEvidence(AppPaths.Index, 0, ""), new UpgradeEvidence(AppPaths.Assets, 0, "")]
                ),
            ]
        );
    }

    /// <summary>
    /// Validates that framework CSS and JS are both present or both absent.
    /// A mismatch indicates a partial/broken template that shouldn't be migrated.
    /// </summary>
    private static string? ValidateFrameworkFileConsistency(CategorizationResult result)
    {
        var hasFrameworkJs = result.ExpectedElements.Any(e =>
            e.Description.Contains("Altinn app frontend JS", StringComparison.OrdinalIgnoreCase)
        );
        var hasFrameworkCss = result.ExpectedElements.Any(e =>
            e.Description.Contains("Altinn app frontend CSS", StringComparison.OrdinalIgnoreCase)
        );

        if (hasFrameworkJs && !hasFrameworkCss)
        {
            return "Framework JS (altinn-app-frontend.js) found but framework CSS (altinn-app-frontend.css) is missing - partial template detected";
        }

        if (hasFrameworkCss && !hasFrameworkJs)
        {
            return "Framework CSS (altinn-app-frontend.css) found but framework JS (altinn-app-frontend.js) is missing - partial template detected";
        }

        return null; // Valid: either both present or both absent
    }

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
