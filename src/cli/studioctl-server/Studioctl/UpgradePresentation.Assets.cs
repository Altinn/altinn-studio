using Altinn.Studio.Cli.Upgrade;
using Altinn.Studio.Cli.Upgrade.v8Tov9.IndexMigration;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.StudioctlServer.Studioctl;

internal static partial class UpgradePresentation
{
    private static string AssetsText(UpgradeFinding finding) =>
        finding.Code switch
        {
            "assets.noIndex" => "No Index.cshtml found",
            "assets.parseFailed" => "Failed to parse Index.cshtml, document is null",
            "assets.reviewIndex" when finding.Disposition == UpgradeDisposition.Blocked =>
                $"Review {AppPaths.Index}. The browser assets cannot be migrated automatically.",
            "assets.reviewIndex" when finding.Detail is IndexIssue issue => IndexReviewText(issue),
            "assets.matchingConfig" => "Kept the matching assets.json",
            "assets.generatedConfig" when finding.Detail is ExternalAssets counts =>
                $"Generated assets.json with {counts.Stylesheets + counts.Scripts} external URL(s)",
            "assets.extractedStyles" when finding.Detail is ExtractedAssets assets => ExtractedFilesText(assets, "CSS"),
            "assets.extractedScripts" when finding.Detail is ExtractedAssets assets => ExtractedFilesText(assets, "JS"),
            "assets.removedIndex" => "Deleted Index.cshtml",
            "v9.assets.conflict" => (
                finding.Disposition == UpgradeDisposition.Blocked
                    ? $"Reconcile the browser assets {finding.Subject} "
                    : ""
            )
                + $"Kept Index.cshtml and the existing {AppPaths.Assets}. Reconcile the external stylesheets and scripts in both files before removing the index.",
            _ => throw new InvalidDataException($"Unknown browser assets finding {finding.Code}."),
        };

    private static string ExtractedFilesText(ExtractedAssets assets, string language)
    {
        var files = assets.Files;
        var path = files[0].Path;
        return $"Extracted {files.Count} inline {language} block(s) to /{path[..path.LastIndexOf('/')]}/";
    }

    private static string IndexReviewText(IndexIssue issue) =>
        issue switch
        {
            IndexIssue.InvalidEncoding =>
                "Kept Index.cshtml because it could not be read as UTF-8. Check its encoding and rerun the upgrade.",
            IndexIssue.Razor razor =>
                "Keeping Index.cshtml due to Razor directives (@if/@else, @Html., @{ } cannot be migrated "
                    + "to a static config file):"
                    + string.Concat(razor.Directives.Select(RazorContext)),
            IndexIssue.UnexpectedMarkup =>
                "Keeping Index.cshtml due to unexpected elements (please review it manually and delete it if you want the auto-generated one)",
            IndexIssue.IncompleteTemplate pair => (pair.Present & FrameworkAssets.Scripts) != 0
                ? "Keeping Index.cshtml: Framework JS (altinn-app-frontend.js) found but framework CSS (altinn-app-frontend.css) is missing - partial template detected"
                : "Keeping Index.cshtml: Framework CSS (altinn-app-frontend.css) found but framework JS (altinn-app-frontend.js) is missing - partial template detected",
            _ => throw new ArgumentOutOfRangeException(nameof(issue)),
        };

    private static string RazorContext(RazorDirective directive)
    {
        var context = directive
            .Context.Replace("\n", " ", StringComparison.Ordinal)
            .Replace("\r", "", StringComparison.Ordinal)
            .Trim();
        var token = directive.Kind == RazorKind.CodeBlock ? "@{ (code block)" : directive.Token;
        return $"\n- {token} at: {context}";
    }
}
