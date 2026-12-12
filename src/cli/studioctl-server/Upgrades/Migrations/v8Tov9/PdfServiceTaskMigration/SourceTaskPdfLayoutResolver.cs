using System.Text;
using System.Text.Json;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.StudioctlServer.Upgrades.Migrations.v8Tov9.PdfServiceTaskMigration;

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
        : SourceTaskPdfLayout;

    /// <summary>
    /// The task's PDF cannot be migrated automatically. <paramref name="Reason"/> says why and what to do.
    /// </summary>
    public sealed record Unresolved(string Reason) : SourceTaskPdfLayout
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
internal sealed class SourceTaskPdfLayoutResolver
{
    private readonly TaskUiSettings _taskUiSettings;

    public SourceTaskPdfLayoutResolver(string projectFolder)
    {
        _taskUiSettings = new TaskUiSettings(projectFolder);
    }

    /// <summary>A path as the upgrade reports it: relative to the project folder, with forward slashes.</summary>
    public string DisplayPath(string path) => _taskUiSettings.DisplayPath(path);

    public SourceTaskPdfLayout Resolve(string taskId)
    {
        // A task id that is not a plain folder name cannot have a task folder (and must not be used to
        // build paths to copy from or to).
        if (_taskUiSettings.UiFolder is not { } uiFolder || !TaskUiSettings.IsPlainFolderName(taskId))
            return new SourceTaskPdfLayout.Automatic();

        var layoutSetsFile = Path.Combine(uiFolder, AppPaths.LayoutSetsFileName);
        return File.Exists(layoutSetsFile)
            ? ResolveFromLayoutSets(uiFolder, layoutSetsFile, taskId)
            : ResolveFromFolder(uiFolder, taskId, taskId);
    }

    /// <summary>
    /// The layout-set migration was held back, so the task's UI is still in a v8 layout set. A custom
    /// layout cannot be copied for the PDF service task until that migration has moved it to a task folder.
    /// </summary>
    private SourceTaskPdfLayout ResolveFromLayoutSets(string uiFolder, string layoutSetsFile, string taskId)
    {
        string? layoutSetId;
        try
        {
            layoutSetId = TaskUiSettings.FindLayoutSetForTask(layoutSetsFile, taskId)?.Id;
        }
        catch (JsonException ex)
        {
            return Unreadable(layoutSetsFile, taskId, ex);
        }

        if (layoutSetId is null || !TaskUiSettings.IsPlainFolderName(layoutSetId))
            return new SourceTaskPdfLayout.Automatic();

        var layout = ResolveFromFolder(uiFolder, layoutSetId, taskId);
        if (layout is not SourceTaskPdfLayout.Custom custom)
            return layout;

        return new SourceTaskPdfLayout.Unresolved(
            $"Task '{taskId}' renders its PDF from the custom layout '{custom.PdfLayoutName}' (pages.pdfLayoutName "
                + $"in layout set '{layoutSetId}'), and its PDF service task needs a layout set of its own, made "
                + "from the task's folder. Layout sets have not been moved to task folders yet, so skipped PDF "
                + "service task insertion - finish the layout-set migration and re-run the upgrade."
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

        try
        {
            var text = Utf8TextFile.Decode(File.ReadAllBytes(settingsFile)).Text;
            using var settings = JsonDocument.Parse(text, TaskUiSettings.JsonOptions);
            if (TaskSettingsDocument.Parse(text) is not { } binding)
            {
                return new SourceTaskPdfLayout.Unresolved(
                    $"{DisplayPath(settingsFile)} must contain one settings object without duplicate or ambiguous "
                        + $"declarations. Skipped PDF service task insertion for '{taskId}' until the file is fixed."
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
                    $"pages.pdfLayoutName in {DisplayPath(settingsFile)} is not a string, so it is unknown which "
                        + $"layout task '{taskId}' renders its PDF from. Skipped PDF service task insertion - set it "
                        + "to the name of the PDF layout (or remove it) and re-run the upgrade."
                ),
            };
        }
        catch (JsonException ex)
        {
            return Unreadable(settingsFile, taskId, ex);
        }
        catch (DecoderFallbackException)
        {
            return new SourceTaskPdfLayout.Unresolved(
                $"{DisplayPath(settingsFile)} cannot be read as UTF-8. Skipped PDF service task insertion for "
                    + $"'{taskId}' until the file is fixed."
            );
        }
    }

    private SourceTaskPdfLayout.Unresolved Unreadable(string file, string taskId, JsonException ex) =>
        new(
            $"{DisplayPath(file)} is not valid JSON ({ex.Message}), so it is unknown whether task '{taskId}' "
                + "renders its PDF from a custom layout (pages.pdfLayoutName). Skipped PDF service task "
                + "insertion - fix the file and re-run the upgrade."
        );
}
