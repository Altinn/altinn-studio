using Altinn.Studio.Common.Domain;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.UpgradeV2.V8ToV9;

/// <summary>What happened to the source task's custom PDF layout after a PDF service task received its own UI folder.</summary>
internal enum PdfSourceDisposition
{
    Removed,
    ListedPage,
    RetainedLayoutSet,
    Referenced,
}

/// <summary>The disposition of a source task's custom PDF layout, with the referring path when kept for a reference.</summary>
internal readonly record struct PdfSourceChange(PdfSourceDisposition Disposition, string? Reference = null);

/// <summary>
/// Removes a source task's <c>pages.pdfLayoutName</c> and layout file once its PDF service task owns the custom PDF
/// layout, unless the page is also listed in page order, retained for layout migration, or referenced elsewhere.
/// </summary>
internal static class PdfSourceLayoutRemover
{
    public static PdfSourceChange Remove(
        MigrationRun run,
        PdfCustomSource source,
        PdfUiIndex uiIndex,
        ValueList<CSharpSource> codeFiles
    )
    {
        if (source.RetainForLayoutMigration)
            return new PdfSourceChange(PdfSourceDisposition.RetainedLayoutSet);

        var name = source.PdfLayoutName;
        if (IsInPageOrder(source.Pages, name))
            return new PdfSourceChange(PdfSourceDisposition.ListedPage);

        if (uiIndex.FindReference(source.FolderName, source.PdfTaskFolderName, name, codeFiles) is { } referrer)
            return new PdfSourceChange(PdfSourceDisposition.Referenced, referrer.Value);

        _ = new V9UiSettingsWriter(source.SettingsFile.Edit).RemovePdfLayoutName();
        if (uiIndex.TryGetLayout(source.FolderName, name, out var layoutFile))
            run.Delete(layoutFile);

        return new PdfSourceChange(PdfSourceDisposition.Removed);
    }

    public static string DescribeChange(string sourceFolder, string name, PdfSourceChange change)
    {
        var what = $"pdfLayoutName and layouts/{name}.json";
        if (change.Disposition == PdfSourceDisposition.Removed)
            return $"Removed {what} from {sourceFolder}, which the PDF no longer uses.";

        var reason = change.Disposition switch
        {
            PdfSourceDisposition.RetainedLayoutSet =>
                "the task folder must still match its original layout set while the remaining bindings are resolved",
            PdfSourceDisposition.ListedPage => $"'{name}' is one of the task's pages too",
            PdfSourceDisposition.Referenced => $"{change.Reference} refers to '{name}'",
            _ => throw new ArgumentOutOfRangeException(nameof(change)),
        };
        return $"Kept {what} in {sourceFolder}, which the PDF no longer uses, since {reason}.";
    }

    private static bool IsInPageOrder(V9UiPages pages, string page)
    {
        if (pages.Order.Contains(page))
            return true;

        if (pages.Groups is not { } groups)
            return false;

        foreach (var group in groups)
        {
            if (group.Contains(page))
                return true;
        }

        return false;
    }
}
