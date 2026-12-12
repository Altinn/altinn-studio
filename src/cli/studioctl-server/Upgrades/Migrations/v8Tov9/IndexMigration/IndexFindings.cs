using Altinn.Studio.Common.Domain;

namespace Altinn.Studio.Cli.Upgrade.v8Tov9.IndexMigration;

// All four cases require a decision about retaining Index.cshtml. Keep the cause available
// even when a missing project prerequisite prevents any edit from being proposed.
internal abstract record IndexIssue : UpgradeDetail
{
    internal sealed record InvalidEncoding(int Offset) : IndexIssue;

    internal sealed record Razor(ValueList<RazorDirective> Directives) : IndexIssue;

    internal sealed record UnexpectedMarkup(ValueList<UnexpectedElement> Elements) : IndexIssue;

    internal sealed record IncompleteTemplate(FrameworkAssets Present) : IndexIssue;
}

internal enum AssetsConflictKind
{
    Directory,
    InvalidEncoding,
    InvalidJson,
    DifferentContent,
}

internal sealed record AssetsConflict(AssetsConflictKind Kind) : UpgradeDetail;

internal sealed record ExternalAssets(int Stylesheets, int Scripts) : UpgradeDetail;

internal sealed record ExtractedAsset(string Path, InlineClassification Classification);

internal sealed record ExtractedAssets(ValueList<ExtractedAsset> Files) : UpgradeDetail;
