namespace Altinn.Studio.Cli.Upgrade.v8Tov9.PdfServiceTaskMigration;

internal enum PdfLayoutIssue
{
    MissingLayout,
    InvalidEntry,
    MissingTaskModel,
    AmbiguousSettings,
    MissingDefaultDataType,
    UnconvertedSummaries,
}

internal enum PdfComponentIssue
{
    InvalidTarget,
    IncompleteSummary,
    MissingType,
}

internal abstract record PdfLayoutOwner
{
    internal sealed record PageProperty(string Name) : PdfLayoutOwner;

    // A layout component without an ID is identified by its one-based position.
    internal sealed record Component(string? Id, int? Position) : PdfLayoutOwner;
}

/// <summary>Why a layout still depends on the source task's UI folder.</summary>
internal abstract record PdfLayoutBlocker
{
    internal sealed record Document(PdfLayoutIssue Issue) : PdfLayoutBlocker;

    internal sealed record InvalidComponent(PdfLayoutOwner.Component Component, PdfComponentIssue Issue)
        : PdfLayoutBlocker;

    internal sealed record UnsupportedComponent(PdfLayoutOwner.Component Component, string Type) : PdfLayoutBlocker;

    // A dynamic expression has no static target name.
    internal sealed record Reference(PdfLayoutOwner Owner, bool IsPageLink, string? Target) : PdfLayoutBlocker;
}
