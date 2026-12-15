using System.Diagnostics.CodeAnalysis;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using Altinn.Studio.Common.Domain;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.Upgrade.v8Tov9.PdfServiceTaskMigration;

/// <summary>What the UI folder of a PDF service task will hold.</summary>
internal abstract record PdfTaskUi
{
    /// <summary>
    /// The layout set Altinn Studio creates for a custom PDF: the PDF layout, with its summaries pointing at
    /// the source task, and no pages, so that anyone who opens the instance while the PDF is generated sees the
    /// app's own waiting view.
    /// </summary>
    public sealed record OwnLayoutSet(UiFolderFiles Files, PdfLayoutRetargetingResult Retargeting) : PdfTaskUi;

    /// <summary>
    /// A copy of the whole source task folder, because the PDF layout refers to content only that folder
    /// has, as <paramref name="Blockers"/> lists. It renders the PDF as before the upgrade. Its settings list
    /// no pages, since v9 shows the pages in <c>pages.order</c> while the task runs.
    /// </summary>
    public sealed record TaskFolderCopy(UiFolderFiles Files, ValueList<string> Blockers) : PdfTaskUi;

    /// <summary>
    /// The PDF layout or the task's settings cannot be read. <paramref name="Finding"/> records the cause.
    /// </summary>
    public sealed record Unresolved(UpgradeFinding Finding) : PdfTaskUi;
}

/// <summary>
/// Plans the UI folder of the PDF service task for a task whose PDF used a custom layout: preferably the
/// layout set Altinn Studio creates for a custom PDF, or a copy of the task folder when the PDF layout
/// cannot leave it (see <see cref="PdfLayoutRetargeting"/>).
/// </summary>
internal static class PdfTaskUiPlanner
{
    private const string SettingsSchema = "https://altinncdn.no/schemas/json/layout/layoutSettings.schema.v1.json";

    private static readonly JsonDocumentOptions _documentOptions = new()
    {
        CommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    private static readonly JsonSerializerOptions _serializerOptions = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    internal static bool RequiresManualLayoutReview(UpgradeApp app, string taskId, SourceTaskPdfLayout.Custom source)
    {
        if (
            !UpgradeApp.IsPlainFolderName(source.PdfLayoutName)
            || !source
                .UiFolder.Combine(AppPaths.LayoutsFolderName)
                .TryCombineSegment($"{source.PdfLayoutName}.json", out var layoutPath)
            || TextFile.TryRead(app, layoutPath) is not { } layoutText
        )
            return true;
        try
        {
            var page = JsonNode.Parse(layoutText.Text, documentOptions: _documentOptions);
            return PdfLayoutRetargeting.Retarget(page, source.PdfLayoutName, taskId).Blockers.Count > 0;
        }
        catch (JsonException)
        {
            return true;
        }
    }

    /// <param name="app">Current app workspace.</param>
    /// <param name="taskId">The data task whose PDF is migrated.</param>
    /// <param name="source">The task's custom PDF layout.</param>
    /// <param name="taskDataType">
    /// The task's data model from applicationmetadata.json, for when its settings have no defaultDataType.
    /// </param>
    public static PdfTaskUi Plan(UpgradeApp app, string taskId, SourceTaskPdfLayout.Custom source, string? taskDataType)
    {
        var settingsPath = source.UiFolder.Combine(AppPaths.TaskSettingsFileName);
        var layoutsDir = source.UiFolder.Combine(AppPaths.LayoutsFolderName);
        if (
            !UpgradeApp.IsPlainFolderName(source.PdfLayoutName)
            || !layoutsDir.TryCombineSegment($"{source.PdfLayoutName}.json", out var layoutPath)
            || !app.Exists(layoutPath)
        )
        {
            var settingsEvidence = app.EvidencePath(settingsPath);
            var layoutsFolder = app.EvidencePath(layoutsDir).Value;
            return new PdfTaskUi.Unresolved(
                UpgradeFinding.Warning(
                    "pdf.missingLayout",
                    $"pages.pdfLayoutName in {settingsEvidence.Value} names the layout '{source.PdfLayoutName}', "
                        + $"which {layoutsFolder} does not have, so "
                        + $"task '{taskId}' has no PDF layout to migrate. Skipped PDF service task insertion - set "
                        + "pdfLayoutName to the name of the PDF layout (or remove it) and re-run the upgrade.",
                    [new UpgradeEvidence(settingsEvidence, 0, "pages.pdfLayoutName")]
                )
            );
        }

        if (!TryReadJson(app, layoutPath, out var layoutText, out var layout, out var layoutError))
            return UnreadableLayout(app.EvidencePath(layoutPath), taskId, layoutError);

        if (!TryReadJson(app, settingsPath, out var settingsText, out var settings, out var settingsError))
            return UnreadableLayout(app.EvidencePath(settingsPath), taskId, settingsError);

        var retargeting = PdfLayoutRetargeting.Retarget(layout, source.PdfLayoutName, taskId);
        var dataType = source.DefaultDataType ?? taskDataType;
        var blockers = retargeting.Blockers;
        if (dataType is null)
            blockers = [.. blockers, "no data model is known for the task (its settings have no defaultDataType)"];
        if (
            blockers.Count > 0
            || dataType is null
            || layout is not JsonObject layoutRoot
            || settings is not JsonObject settingsRoot
        )
        {
            return new PdfTaskUi.TaskFolderCopy(
                CopyWithoutPages(app, source.UiFolder, settings as JsonObject, settingsText),
                blockers
            );
        }

        return new PdfTaskUi.OwnLayoutSet(
            new UiFolderFiles([
                KeyValuePair.Create(
                    AppPaths.TaskSettingsFileName,
                    settingsText.Encode(
                        PdfTaskSettings(settingsRoot, source.PdfLayoutName, dataType).ToJsonString(_serializerOptions)
                    )
                ),
                KeyValuePair.Create(
                    $"layouts/{source.PdfLayoutName}.json",
                    layoutText.Encode(
                        LayoutJsonComments.Restore(layoutText.Text, layoutRoot.ToJsonString(_serializerOptions))
                    )
                ),
            ]),
            retargeting
        );
    }

    /// <summary>
    /// A migrated PDF can still render from a copy after its source task lost both enablePdfCreation
    /// and pdfLayoutName. Require a shared page as evidence of a copy, then recheck the current PDF
    /// itself. A standalone custom layout may legitimately use components we cannot retarget.
    /// </summary>
    public static (string Layout, ValueList<string> Blockers)? ReviewCopy(
        UpgradeApp app,
        string taskId,
        AppPath taskFolder,
        AppPath pdfFolder
    )
    {
        var settingsPath = pdfFolder.Combine(AppPaths.TaskSettingsFileName);
        if (TextFile.TryRead(app, settingsPath) is not { } settingsTextFile)
            return null;

        var options = _documentOptions with { AllowDuplicateProperties = false };
        JsonObject? settings;
        try
        {
            settings = JsonNode.Parse(settingsTextFile.Text, documentOptions: options) as JsonObject;
        }
        catch (JsonException)
        {
            // Unreadable files are not evidence of a previous copy.
            return null;
        }

        if (
            settings?["pages"] is not JsonObject pages
            || pages["order"] is not JsonArray { Count: 0 }
            || pages.ContainsKey("groups")
            || StringValue(pages["pdfLayoutName"]) is not { } name
            || !UpgradeApp.IsPlainFolderName(name)
        )
            return null;

        var layouts = pdfFolder.Combine(AppPaths.LayoutsFolderName);
        if (
            !layouts.TryCombineSegment($"{name}.json", out var pdf)
            || !app.Exists(pdf)
            || !HasCopiedPage(app, taskFolder, layouts, pdf)
            || TextFile.TryRead(app, pdf) is not { } pdfText
        )
            return null;

        JsonNode? layout;
        try
        {
            // Fixing an unsupported component might make the layout convertible without actually
            // pointing its summaries at the source task. Compare the proposal without writing it.
            layout = JsonNode.Parse(pdfText.Text, documentOptions: options);
        }
        catch (JsonException)
        {
            // Unreadable files are not evidence of a previous copy.
            return null;
        }

        var proposed = layout?.DeepClone();
        var blockers = PdfLayoutRetargeting.Retarget(proposed, name, taskId).Blockers;
        if (blockers.Count > 0)
            return (name, blockers);
        if (V9TaskSettingsDocument.Parse(settingsTextFile.Text) is not { } binding)
            return (name, ["the PDF settings contain ambiguous declarations"]);
        if (binding.DefaultDataType is null)
            return (name, ["the PDF settings have no defaultDataType"]);
        if (!JsonNode.DeepEquals(layout, proposed))
            return (name, ["its summaries still need to be converted or pointed at the source task"]);
        return null;
    }

    private static bool HasCopiedPage(UpgradeApp app, AppPath taskFolder, AppPath layouts, AppPath pdf)
    {
        var taskLayouts = taskFolder.Combine(AppPaths.LayoutsFolderName);
        foreach (var file in app.EnumerateFiles(layouts, "*.json", recursive: false, skipBuildOutput: false))
        {
            if (string.Equals(file.Value, pdf.Value, app.PathComparison))
                continue;

            if (
                taskLayouts.TryCombineSegment(file.FileName, out var originalPath)
                && app.Read(originalPath) is { } original
                && app.Read(file) is { } current
                && current.Bytes.Span.SequenceEqual(original.Bytes.Span)
            )
                return true;
        }
        return false;
    }

    /// <summary>
    /// The settings Altinn Studio gives a PDF service task's layout set, keeping the source task's
    /// <c>hideAppNameInPdf</c>: a folder's own value overrides the app's for the PDF it renders. The order lists
    /// no page, since v9 shows the pages it lists while the task runs.
    /// </summary>
    private static JsonObject PdfTaskSettings(JsonObject source, string pdfLayoutName, string dataType)
    {
        var pages = new JsonObject { ["pdfLayoutName"] = pdfLayoutName, ["order"] = new JsonArray() };
        if ((source["pages"] as JsonObject)?["hideAppNameInPdf"] is { } hideAppNameInPdf)
            pages["hideAppNameInPdf"] = hideAppNameInPdf.DeepClone();

        return new JsonObject
        {
            ["$schema"] = StringValue(source["$schema"]) ?? SettingsSchema,
            ["pages"] = pages,
            ["defaultDataType"] = dataType,
        };
    }

    /// <summary>
    /// A copy of the task folder whose settings list no pages: <c>pages.order</c> is empty and
    /// <c>pages.groups</c>, which the frontend reads instead of an order, is gone. Settings without a
    /// <c>pages</c> object are copied as they are.
    /// </summary>
    private static UiFolderFiles CopyWithoutPages(
        UpgradeApp app,
        AppPath folder,
        JsonObject? settings,
        TextFile settingsText
    )
    {
        var copy = UiFolderFiles.CopyOf(app, folder);
        if (settings?.DeepClone() is not JsonObject copiedSettings || copiedSettings["pages"] is not JsonObject pages)
            return copy;

        pages.Remove("groups");
        pages["order"] = new JsonArray();
        return copy.With(
            AppPaths.TaskSettingsFileName,
            settingsText.Encode(
                LayoutJsonComments.Restore(settingsText.Text, copiedSettings.ToJsonString(_serializerOptions))
            )
        );
    }

    private static bool TryReadJson(
        UpgradeApp app,
        AppPath file,
        [NotNullWhen(true)] out TextFile? text,
        out JsonNode? node,
        out string error
    )
    {
        if (TextFile.TryRead(app, file) is not { } decoded)
        {
            text = null;
            node = null;
            error = "invalid UTF-8";
            return false;
        }

        try
        {
            node = JsonNode.Parse(decoded.Text, documentOptions: _documentOptions);
            text = decoded;
            error = "";
            return true;
        }
        catch (JsonException ex)
        {
            text = null;
            node = null;
            error = ex.Message;
            return false;
        }
    }

    private static PdfTaskUi.Unresolved UnreadableLayout(AppPath readingPath, string taskId, string reason) =>
        new(
            UpgradeFinding.Warning(
                "pdf.unreadableLayout",
                $"{readingPath.Value} cannot be read ({reason}), so the PDF layout of task '{taskId}' "
                    + "cannot be migrated. Skipped PDF service task insertion - fix the file and re-run the upgrade.",
                [new UpgradeEvidence(readingPath)]
            )
        );

    private static string? StringValue(JsonNode? node) =>
        node is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;

    /// <summary>
    /// A UTF-8 file's text, and the traits a file written in its style keeps: byte order mark, line endings
    /// and trailing newline.
    /// </summary>
    private sealed record TextFile(string Text, bool HadBom)
    {
        private string LineEnding => Text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";

        public static TextFile? TryRead(UpgradeApp app, AppPath path) =>
            app.Read(path) is { } file && file.TryDecodeUtf8(out var decoded)
                ? new TextFile(decoded.Text, decoded.HadBom)
                : null;

        public byte[] Encode(string text)
        {
            text = text.Replace("\r\n", "\n", StringComparison.Ordinal);
            if (LineEnding == "\r\n")
                text = text.Replace("\n", "\r\n", StringComparison.Ordinal);
            if (Text.EndsWith('\n'))
                text += LineEnding;

            return AppFileText.Encode(text, HadBom);
        }
    }
}
