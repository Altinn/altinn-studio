using Altinn.Studio.Cli.Upgrade.v8Tov9.CSharpApiMigration;
using Altinn.Studio.Common.Domain;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.Upgrade.v8Tov9.PdfServiceTaskMigration;

internal sealed record PdfProcessCount(int Count) : UpgradeDetail;

internal sealed record PdfSourceCount(int Count) : UpgradeDetail;

internal sealed record PdfSourceElement(string Name) : UpgradeDetail;

internal sealed record PdfGateway(string GatewayId, bool UsesCustomLayout) : UpgradeDetail;

internal sealed record PdfFlowConflict(string FlowId) : UpgradeDetail;

internal sealed record PdfModels(ValueList<string> DataTypes, ValueList<CSharpLocation> CreationSites = default)
    : UpgradeDetail;

internal sealed record PdfLayoutSet(string LayoutSetId, string Name) : UpgradeDetail;

internal sealed record PdfMissingLayout(string Name, string Folder) : UpgradeDetail;

internal sealed record PdfLayoutFolders(string Source, string Destination, string Name) : UpgradeDetail
{
    internal static PdfLayoutFolders From(SourceTaskPdfLayout.Custom source, SourceTaskPdfLayoutResolver resolver) =>
        new(resolver.DisplayPath(source.UiFolder), resolver.DisplayPath(source.PdfTaskUiFolder), source.PdfLayoutName);

    internal ValueList<LayoutPageTransfer> Transfers(IEnumerable<UiFileWrite> files, PdfSourceChange original)
    {
        var copies = files
            .Where(file => LayoutPageTransfer.IsPage(file.RelativePath))
            .Select(file => new LayoutPageCopy(
                $"{Source}/{file.RelativePath}",
                $"{Destination}/{file.RelativePath}",
                file.AlreadyPresent
            ));
        var pdf = $"{Source}/{AppPaths.LayoutsFolderName}/{Name}.json";
        return LayoutPageTransfer.From(
            copies,
            path => original.Disposition == PdfSourceDisposition.Removed && path == pdf
        );
    }

    internal UpgradeEvidence SourceSettings(string taskId) => Settings(Source, taskId);

    internal UpgradeEvidence DestinationSettings(string taskId) => Settings(Destination, taskId);

    private UpgradeEvidence Settings(string folder, string taskId) =>
        new($"{folder}/{AppPaths.TaskSettingsFileName}", 0, "pages.pdfLayoutName")
        {
            Pdf = new PdfLayoutLocation(taskId, Name),
        };
}

internal enum PdfSourceDisposition
{
    Removed,
    InvalidSettings,
    ListedPage,
    RetainedLayoutSet,
    Referenced,
    UnsafeEdit,
}

internal readonly record struct PdfSourceChange(PdfSourceDisposition Disposition, string? Reference = null);

internal sealed record PdfLayoutChange(
    PdfLayoutFolders Folders,
    PdfSourceChange Original,
    ValueList<LayoutPageTransfer> Transfers
) : LayoutPageChanges(Transfers);

internal sealed record PdfFolderCopy(
    PdfLayoutFolders Folders,
    ValueList<PdfLayoutBlocker> Blockers,
    PdfSourceChange? Original = null,
    ValueList<LayoutPageTransfer> Transfers = default
) : LayoutPageChanges(Transfers)
{
    // The destination is where the work remains, whether we made the copy or rediscovered it.
    internal UpgradeFinding Review(string taskId) =>
        UpgradeFinding.Manual("pdf.reviewCopiedFolder", this, taskId, [Folders.DestinationSettings(taskId)]);
}

internal sealed record PdfSummaries(
    ValueList<PdfLayoutOwner.Component> Components,
    bool ConvertedExcludedChildren,
    ValueList<string> DroppedProperties
) : UpgradeDetail;

internal sealed record PendingPdfTasks(ValueList<string> TaskIds) : UpgradeDetail;

internal sealed record UnboundPdfModel(string? DataType) : UpgradeDetail;
