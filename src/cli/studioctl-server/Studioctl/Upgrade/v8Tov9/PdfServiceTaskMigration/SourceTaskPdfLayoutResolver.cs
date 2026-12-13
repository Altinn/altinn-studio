using System.Text.Json;
using Altinn.Studio.Cli.Upgrade.v8Tov9.LayoutSetsMigration;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.Upgrade.v8Tov9.PdfServiceTaskMigration;

/// <summary>
/// What a task's legacy PDF was rendered from, which decides how its PDF service task must render.
/// </summary>
internal abstract record SourceTaskPdfLayout
{
    /// <summary>
    /// The task's settings name no <c>pages.pdfLayoutName</c>: the legacy PDF showed the task's pages in
    /// summary mode, which is what a PDF service task with <c>autoPdfTaskIds</c> renders.
    /// </summary>
    public sealed record Automatic : SourceTaskPdfLayout;

    /// <summary>
    /// The settings in the task folder <paramref name="UiFolder"/> name the custom layout
    /// <paramref name="PdfLayoutName"/>, which the legacy PDF rendered instead of the task's pages. The
    /// PDF service task renders it from a copy of the task folder in <paramref name="PdfTaskUiFolder"/>.
    /// </summary>
    public sealed record Custom(string UiFolder, string PdfTaskUiFolder, string PdfLayoutName, string? DefaultDataType)
        : SourceTaskPdfLayout
    {
        // Both folders must still agree when the layout migration resumes.
        internal bool RetainForLayoutMigration { get; init; }
    }

    /// <summary>
    /// The task's PDF cannot be migrated automatically. <paramref name="Finding"/> records the cause.
    /// </summary>
    public sealed record Unresolved(UpgradeFinding Finding) : SourceTaskPdfLayout
    {
        // The source layout can still be inspected before the task folder exists.
        internal Custom? Source { get; init; }
    }
}

/// <summary>
/// Finds the UI settings a task's legacy PDF was rendered with. The legacy PDF was generated while the
/// data task was the current task, so the frontend rendered it from that task's UI settings, honoring
/// <c>pages.pdfLayoutName</c>.
///
/// This job runs after the layout-set migration, so the settings are in the task folder
/// (<c>ui/&lt;taskId&gt;/Settings.json</c>) - unless that migration was held back, in which case
/// <c>layout-sets.json</c> still maps the task to its layout set folder.
/// </summary>
internal sealed class SourceTaskPdfLayoutResolver(TaskUiSettings taskUiSettings)
{
    /// <summary>A path as the upgrade reports it: relative to the project folder, with forward slashes.</summary>
    public string DisplayPath(string path) => taskUiSettings.DisplayPath(path);

    public SourceTaskPdfLayout Resolve(string taskId)
    {
        // A task id that is not a plain folder name cannot have a task folder (and must not be used to
        // build paths to copy from or to).
        if (taskUiSettings.UiFolder is not { } uiFolder || !TaskUiSettings.IsPlainFolderName(taskId))
            return new SourceTaskPdfLayout.Automatic();

        return taskUiSettings.LayoutSets is { } mapping
            ? ResolveFromLayoutSets(uiFolder, mapping, taskId)
            : ResolveFromFolder(uiFolder, taskId, taskId);
    }

    /// <summary>
    /// A v8 mapping may still be needed by another task. Use a custom layout only from a
    /// verified task folder. Otherwise report the original set that still needs conversion.
    /// </summary>
    private SourceTaskPdfLayout ResolveFromLayoutSets(string uiFolder, LayoutSetFile mapping, string taskId)
    {
        var layoutSetsFile = Path.Combine(uiFolder, AppPaths.LayoutSetsFileName);
        if (mapping.Document is not { } document)
        {
            var diagnostic = mapping.InvalidEncoding
                ? "invalid UTF-8"
                : mapping.Diagnostic ?? "unexpected layout-sets.json structure";
            return Unreadable(layoutSetsFile, taskId, diagnostic);
        }

        var layoutSetId = document.FirstForTask(taskId)?.Id;
        if (layoutSetId is null || !TaskUiSettings.IsPlainFolderName(layoutSetId))
            return new SourceTaskPdfLayout.Automatic();

        var layout = ResolveFromFolder(uiFolder, layoutSetId, taskId);
        if (layout is not SourceTaskPdfLayout.Custom custom)
            return layout;

        if (
            taskUiSettings.CanUseTaskFolder(taskId)
            && ResolveFromFolder(uiFolder, taskId, taskId) is SourceTaskPdfLayout.Custom ready
        )
            return ready with { RetainForLayoutMigration = true };

        return new SourceTaskPdfLayout.Unresolved(
            UpgradeFinding.Review(
                "pdf.pendingLayoutSet",
                $"Task '{taskId}' renders its PDF from the custom layout '{custom.PdfLayoutName}' (pages.pdfLayoutName "
                    + $"in layout set '{layoutSetId}'), and its PDF service task needs a layout set of its own, made "
                    + "from the task's folder. Layout sets have not been moved to task folders yet, so skipped PDF "
                    + "service task insertion - finish the layout-set migration and re-run the upgrade.",
                [new UpgradeEvidence(DisplayPath(layoutSetsFile), 0, layoutSetId)]
            )
        )
        {
            Source = custom,
        };
    }

    private SourceTaskPdfLayout ResolveFromFolder(string uiFolder, string folderName, string taskId)
    {
        var folder = Path.Combine(uiFolder, folderName);
        var settingsFile = Path.Combine(folder, AppPaths.TaskSettingsFileName);
        if (!File.Exists(settingsFile))
            return new SourceTaskPdfLayout.Automatic();

        var displaySettings = DisplayPath(settingsFile);
        if (!AppFile.TryDecodeUtf8(File.ReadAllBytes(settingsFile), out var decoded))
        {
            return new SourceTaskPdfLayout.Unresolved(
                UpgradeFinding.Review(
                    "pdf.invalidSettingsEncoding",
                    $"{displaySettings} cannot be read as UTF-8. Skipped PDF service task insertion for "
                        + $"'{taskId}' until the file is fixed.",
                    [new UpgradeEvidence(displaySettings)]
                )
            );
        }

        try
        {
            var text = decoded.Text;
            using var settings = JsonDocument.Parse(text, TaskUiSettings.JsonOptions);
            if (V9TaskSettingsDocument.Parse(text) is not { } binding)
            {
                return new SourceTaskPdfLayout.Unresolved(
                    UpgradeFinding.Review(
                        "pdf.ambiguousSettings",
                        $"{displaySettings} must contain one settings object without duplicate or ambiguous "
                            + $"declarations. Skipped PDF service task insertion for '{taskId}' until the file is fixed.",
                        [new UpgradeEvidence(displaySettings, 0, "pages.pdfLayoutName")]
                    )
                );
            }

            if (
                settings.RootElement.ValueKind != JsonValueKind.Object
                || !settings.RootElement.TryGetProperty("pages", out var pages)
                || pages.ValueKind != JsonValueKind.Object
                || !pages.TryGetProperty("pdfLayoutName", out var pdfLayoutName)
            )
            {
                return new SourceTaskPdfLayout.Automatic();
            }

            // The frontend renders the custom layout whenever pdfLayoutName is set to a non-empty value.
            return pdfLayoutName.ValueKind switch
            {
                JsonValueKind.String when pdfLayoutName.GetString() is { Length: > 0 } name =>
                    new SourceTaskPdfLayout.Custom(
                        folder,
                        Path.Combine(uiFolder, PdfProcessRewriter.PdfTaskIdFor(taskId)),
                        name,
                        binding.DefaultDataType
                    ),
                JsonValueKind.String or JsonValueKind.Null => new SourceTaskPdfLayout.Automatic(),
                _ => new SourceTaskPdfLayout.Unresolved(
                    UpgradeFinding.Review(
                        "pdf.invalidLayoutName",
                        $"pages.pdfLayoutName in {displaySettings} is not a string, so it is unknown which "
                            + $"layout task '{taskId}' renders its PDF from. Skipped PDF service task insertion - set it "
                            + "to the name of the PDF layout (or remove it) and re-run the upgrade.",
                        [new UpgradeEvidence(displaySettings, 0, "pages.pdfLayoutName")]
                    )
                ),
            };
        }
        catch (JsonException ex)
        {
            return Unreadable(settingsFile, taskId, ex.Message);
        }
    }

    private SourceTaskPdfLayout.Unresolved Unreadable(string file, string taskId, string diagnostic)
    {
        var displayFile = DisplayPath(file);
        return new(
            UpgradeFinding.Review(
                "pdf.unreadableSettings",
                $"{displayFile} is not valid JSON ({diagnostic}), so it is unknown whether task '{taskId}' "
                    + "renders its PDF from a custom layout (pages.pdfLayoutName). Skipped PDF service task "
                    + "insertion - fix the file and re-run the upgrade.",
                [new UpgradeEvidence(displayFile)]
            )
        );
    }
}
