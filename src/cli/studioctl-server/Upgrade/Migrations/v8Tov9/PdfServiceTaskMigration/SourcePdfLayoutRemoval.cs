using System.Text.Json;
using System.Text.Json.Nodes;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.Upgrade.v8Tov9.PdfServiceTaskMigration;

/// <summary>
/// Removes a data task's own PDF layout once the task's PDF service task renders the PDF from a folder of
/// its own: the layout file and <c>pages.pdfLayoutName</c> in the task's settings. Left in place, Altinn
/// Studio would keep showing them as the task's PDF, where editing them changes nothing. A layout that is
/// also one of the task's pages, or that something else refers to, is kept.
/// </summary>
internal static class SourcePdfLayoutRemoval
{
    private const string PropertyName = "pdfLayoutName";

    private static readonly JsonDocumentOptions _lenientOptions = new()
    {
        CommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    /// <summary>Folders under the app folder that hold no app code of the developer's.</summary>
    private static readonly HashSet<string> _skippedFolders = new(StringComparer.Ordinal)
    {
        "bin",
        "obj",
        "node_modules",
        ".git",
    };

    /// <summary>Removes the task's PDF layout if it is safe to, and says what was done.</summary>
    public static async Task<(PdfSourceChange Change, IReadOnlyList<WorkspaceEdit> Edits)> Plan(
        UpgradeApp app,
        SourceTaskPdfLayout.Custom source
    )
    {
        if (source.RetainForLayoutMigration)
            return (new(PdfSourceDisposition.RetainedLayoutSet), []);

        var name = source.PdfLayoutName;
        var settingsPath = source.UiFolder.Combine(AppPaths.TaskSettingsFileName);
        if (
            await app.Read(settingsPath, CancellationToken.None) is not { } settingsFile
            || !settingsFile.TryAsText(out var settingsDoc)
        )
            return (new(PdfSourceDisposition.InvalidSettings), []);
        if (JsonNode.Parse(settingsDoc.Text, documentOptions: _lenientOptions) is not JsonObject settings)
            return (new(PdfSourceDisposition.InvalidSettings), []);

        if (IsInPageOrder(settings, name))
            return (new(PdfSourceDisposition.ListedPage), []);

        if (FindReference(app, source) is { } referrer)
            return (new(PdfSourceDisposition.Referenced, app.EvidencePath(referrer).Value), []);

        if (
            WithoutPdfLayoutName(settingsDoc.Text, settings) is not { } updated
            || settingsDoc.ReplaceVerbatim(updated) is not { } settingsEdit
        )
            return (new(PdfSourceDisposition.UnsafeEdit), []);

        // Settings first: should the run stop in between, a layout file nothing names is harmless, while a
        // pdfLayoutName naming a missing layout is not.
        var edits = new List<WorkspaceEdit> { settingsEdit };
        if (
            source.UiFolder.Combine(AppPaths.LayoutsFolderName).TryCombineSegment($"{name}.json", out var layoutPath)
            && await app.Read(layoutPath, CancellationToken.None) is { } layoutFile
        )
            edits.Add(layoutFile.Delete());
        return (new(PdfSourceDisposition.Removed), edits);
    }

    private static bool IsInPageOrder(JsonObject settings, string page)
    {
        if (settings["pages"] is not JsonObject pages)
            return false;

        var orders = new List<JsonNode?> { pages["order"] };
        if (pages["groups"] is JsonArray groups)
            orders.AddRange(groups.Select(group => (group as JsonObject)?["order"]));

        return orders
            .OfType<JsonArray>()
            .SelectMany(order => order)
            .Any(entry => entry is JsonValue value && value.TryGetValue<string>(out var text) && text == page);
    }

    /// <summary>
    /// A file, other than the layout and its task's settings, that names the layout as a string: a layout
    /// in the app's UI folders, outside the PDF service task's own folder, or the app's code. Settings files
    /// name only their own folder's pages.
    /// </summary>
    private static AppPath? FindReference(UpgradeApp app, SourceTaskPdfLayout.Custom source)
    {
        var literal = $"\"{source.PdfLayoutName}\"";
        source
            .UiFolder.Combine(AppPaths.LayoutsFolderName)
            .TryCombineSegment($"{source.PdfLayoutName}.json", out var layoutFile);
        var uiFolder = source.UiFolder.Parent ?? app.UiPath;
        var appFolder = uiFolder.Parent;

        var uiFiles = app.EnumerateFiles(uiFolder, "*.json", recursive: true, skipBuildOutput: false)
            .Where(file =>
                (layoutFile is null || !string.Equals(file.Value, layoutFile.Value, app.PathComparison))
                && file.FileName != AppPaths.TaskSettingsFileName
                && !file.IsUnder(source.PdfTaskUiFolder, app.PathComparison)
            );

        return uiFiles
            .Concat(CodeFiles(app, appFolder))
            .FirstOrDefault(file =>
                app.Read(file) is { } content
                && RawTextBytes.DecodeLossyUtf8(content.Bytes.Span).Contains(literal, StringComparison.Ordinal)
            );
    }

    private static IEnumerable<AppPath> CodeFiles(UpgradeApp app, AppPath? folder)
    {
        foreach (var file in app.EnumerateFiles(folder, "*.cs", recursive: false))
            yield return file;

        foreach (var subfolder in app.EnumerateDirectories(folder))
        {
            if (_skippedFolders.Contains(subfolder.FileName))
                continue;
            foreach (var file in CodeFiles(app, subfolder))
                yield return file;
        }
    }

    /// <summary>
    /// The settings text without the line holding <c>pdfLayoutName</c>, and without the comma that leaves
    /// dangling when it was the last property of <c>pages</c>. Null unless the result is exactly the same
    /// JSON minus that property, parsing as strictly as the original does.
    /// </summary>
    private static string? WithoutPdfLayoutName(string text, JsonObject settings)
    {
        var lines = text.Split('\n');
        if (lines.Count(IsPdfLayoutNameLine) != 1)
            return null;

        var kept = new List<string>(lines.Length);
        for (var index = 0; index < lines.Length; index++)
        {
            if (!IsPdfLayoutNameLine(lines[index]))
            {
                kept.Add(lines[index]);
                continue;
            }

            var next = lines.Skip(index + 1).Select(line => line.TrimStart()).FirstOrDefault(line => line.Length > 0);
            if (next is not null && next.StartsWith('}') && kept.Count > 0)
            {
                // Drop only the comma, keeping any trailing whitespace such as the '\r' of CRLF files.
                var previous = kept[^1];
                var content = previous.TrimEnd();
                if (content.EndsWith(','))
                    kept[^1] = content[..^1] + previous[content.Length..];
            }
        }

        var result = string.Join('\n', kept);
        var expected = settings.DeepClone();
        (expected["pages"] as JsonObject)?.Remove(PropertyName);
        try
        {
            var strict = IsStrictJson(text);
            var actual = strict ? JsonNode.Parse(result) : JsonNode.Parse(result, documentOptions: _lenientOptions);
            return JsonNode.DeepEquals(actual, expected) ? result : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>Whether the line holds <c>"pdfLayoutName": "&lt;name&gt;"</c>, an optional comma, and nothing else.</summary>
    private static bool IsPdfLayoutNameLine(string line)
    {
        var trimmed = line.Trim();
        var quotedName = $"\"{PropertyName}\"";
        if (!trimmed.StartsWith(quotedName, StringComparison.Ordinal))
            return false;

        var rest = trimmed[quotedName.Length..].TrimStart();
        if (!rest.StartsWith(':'))
            return false;

        var value = rest[1..].Trim();
        if (value.EndsWith(','))
            value = value[..^1].TrimEnd();

        try
        {
            return JsonNode.Parse(value) is JsonValue parsed && parsed.TryGetValue<string>(out _);
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static bool IsStrictJson(string text)
    {
        try
        {
            JsonNode.Parse(text);
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }
}
