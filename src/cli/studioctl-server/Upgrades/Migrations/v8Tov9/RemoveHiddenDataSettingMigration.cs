using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.Upgrade.v8Tov9;

/// <summary>
/// Keeps the v8 hidden-data behavior for apps that depend on it. v9 turns <c>AppSettings:RemoveHiddenData</c> on
/// by default where v8 left it off, so when a task ends, data bound only to hidden components is deleted and
/// hidden repeating-group rows are removed. When no appsettings file sets the key and the layouts can hide bound
/// data - a hidden component that binds data or is an upload, or contains components that do, a hidden page
/// with such components, a repeating group with <c>hiddenRow</c>, or options with a <c>checked</c> binding,
/// whose unchecked rows v9 treats as hidden - this sets it to false in <c>appsettings.json</c>.
/// A component with <c>removeWhenHidden: false</c> keeps its data and is left out.
///
/// The line is inserted in place to keep formatting and comments, and the edit is kept only when the file then
/// holds the same configuration plus the setting; otherwise a to-do says what to add. Runs after the layout
/// migration, which turns RuleConfiguration.json conditional rendering into <c>hidden</c> expressions, and after
/// the layout sets have moved to UI folders, so the files it names are the ones v9 reads.
/// </summary>
internal static partial class RemoveHiddenDataSettingMigration
{
    internal const string SectionName = "AppSettings";
    internal const string SettingName = "RemoveHiddenData";

    private static readonly JsonDocumentOptions _options = new()
    {
        AllowTrailingCommas = true,
        CommentHandling = JsonCommentHandling.Skip,
        // Fail the parse instead of the first lookup, which throws an ArgumentException rather than a JsonException.
        AllowDuplicateProperties = false,
    };

    [GeneratedRegex("""^(\s*)"AppSettings"\s*:\s*\{\s*(//.*)?$""", RegexOptions.IgnoreCase)]
    private static partial Regex SectionStartLine();

    public static async Task<MigrationResult> Plan(string projectFolder, string appFolder, CancellationToken token)
    {
        var file = Path.Combine(appFolder, AppPaths.AppSettingsFileName);
        var (configured, original) = await ReadSettings(appFolder, file, token);
        if (configured)
            return new MigrationResult();

        var affected = await FindHiddenBoundData(projectFolder, token);
        if (affected.Count == 0)
            return new MigrationResult();

        var path = UpgradeEvidence.Relative(projectFolder, file);
        UpgradeEvidence[] sites =
        [
            new(path, 0, $"{SectionName}:{SettingName}"),
            .. affected.Select(item => UpgradeEvidence.File(item.File, symbol: item.ComponentId ?? "")),
        ];
        var listed = string.Join(", ", affected.Take(5).Select(item => item.Description));
        var count = affected.Count;
        if (original is not null && TryAddSetting(file, original) is { } edit)
        {
            return new MigrationResult(
                findings:
                [
                    UpgradeFinding.Info(
                        "hiddenData.keep",
                        "v9 removes data in hidden fields by default when a task ends. This app has hidden fields that "
                            + $"hold data, such as {listed} ({count} in total), so the upgrade set "
                            + $"{SectionName}:{SettingName} to false in appsettings.json to keep the v8 behavior. To use "
                            + "the v9 behavior, remove the setting or set it to true, and set \"removeWhenHidden\": false "
                            + "on components whose data must be kept.",
                        sites
                    ),
                ],
                edits: [edit]
            );
        }
        return new MigrationResult(
            findings:
            [
                UpgradeFinding.Manual(
                    "hiddenData.review",
                    "v9 removes data in hidden fields by default when a task ends, and this app has hidden fields that "
                        + $"hold data, such as {listed} ({count} in total). appsettings.json could not be "
                        + $"edited safely, so add \"{SectionName}\": {{ \"{SettingName}\": false }} to it to keep the v8 "
                        + "behavior.",
                    sites
                ),
            ]
        );
    }

    private static async Task<List<(string File, string? ComponentId, string Description)>> FindHiddenBoundData(
        string projectFolder,
        CancellationToken token
    )
    {
        var affected = new List<(string File, string? ComponentId, string Description)>();
        var workspace = await LayoutMigrationWorkspace.Load(projectFolder, token);
        foreach (var document in workspace?.Documents ?? [])
        {
            if ((document.Root as JsonObject)?["data"] is not JsonObject data)
                continue;

            var file = UpgradeEvidence.Relative(projectFolder, document.FilePath);
            var displayFile = file.Replace('/', Path.DirectorySeparatorChar);
            var components = (data["layout"] as JsonArray)?.OfType<JsonObject>().ToList() ?? [];
            var componentsById = new Dictionary<string, JsonObject>(StringComparer.Ordinal);
            foreach (var component in components)
            {
                if (IdOf(component) is { } id)
                    componentsById.TryAdd(id, component);
            }

            if (IsSet(data["hidden"]) && components.Any(HoldsData))
                affected.Add((file, null, $"{displayFile} (hidden page)"));

            foreach (var component in components)
            {
                if (KeepsDataWhenHidden(component))
                    continue;

                if (IsSet(component["hidden"]) && RemovesBoundData(component, componentsById, []))
                {
                    var id = IdOf(component);
                    affected.Add((file, id, $"{displayFile}: {id}"));
                }
                else if (IsSet(component["hiddenRow"]))
                {
                    var id = IdOf(component);
                    affected.Add((file, id, $"{displayFile}: {id} (hidden rows)"));
                }
                else if (KeepsUncheckedRows(component))
                {
                    var id = IdOf(component);
                    affected.Add((file, id, $"{displayFile}: {id} (unchecked rows)"));
                }
            }
        }

        return affected;
    }

    /// <summary>
    /// Whether any appsettings file sets AppSettings:RemoveHiddenData, nested or as the flattened root key
    /// <c>"AppSettings:RemoveHiddenData"</c>. Either value means the app already chose, so neither is
    /// second-guessed. Configuration keys are case-insensitive, so they are matched that way. Adding the nested
    /// key next to a flattened one would also stop the app from starting: .NET refuses a duplicate key.
    /// </summary>
    private static async Task<(bool Configured, byte[]? Original)> ReadSettings(
        string appFolder,
        string baseFile,
        CancellationToken token
    )
    {
        byte[]? original = null;
        if (!Directory.Exists(appFolder))
            return (false, original);

        foreach (
            var file in Directory.EnumerateFiles(
                appFolder,
                AppPaths.AppSettingsFilePattern,
                SearchOption.TopDirectoryOnly
            )
        )
        {
            var bytes = await File.ReadAllBytesAsync(file, token);
            if (
                string.Equals(
                    file,
                    baseFile,
                    OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal
                )
            )
                original = bytes;

            JsonNode? root;
            try
            {
                root = JsonNode.Parse(Utf8TextFile.Decode(bytes).Text, documentOptions: _options);
            }
            catch (Exception error) when (error is JsonException or DecoderFallbackException)
            {
                continue;
            }

            if (root is not JsonObject rootObject)
                continue;

            if (rootObject.Any(p => p.Key.Equals($"{SectionName}:{SettingName}", StringComparison.OrdinalIgnoreCase)))
                return (true, original);

            var section =
                rootObject.FirstOrDefault(p => p.Key.Equals(SectionName, StringComparison.OrdinalIgnoreCase)).Value
                as JsonObject;
            if (section?.Any(p => p.Key.Equals(SettingName, StringComparison.OrdinalIgnoreCase)) == true)
                return (true, original);
        }

        return (false, original);
    }

    /// <summary>
    /// Inserts <c>"RemoveHiddenData": false</c> as the first line of the AppSettings section, or a new section as
    /// the first property of the file, and writes the file only when it then parses to the original configuration
    /// plus the setting. Keeps the BOM and line endings.
    /// </summary>
    private static DocumentEdit? TryAddSetting(string file, byte[] bytes)
    {
        string text;
        try
        {
            text = Utf8TextFile.Decode(bytes).Text;
        }
        catch (DecoderFallbackException)
        {
            return null;
        }

        if (WithSetting(text) is not { } setting || InsertLines(text, setting.HasSection) is not { } candidate)
            return null;

        try
        {
            if (!JsonNode.DeepEquals(JsonNode.Parse(candidate, documentOptions: _options), setting.Expected))
                return null;
        }
        catch (JsonException)
        {
            return null;
        }

        return Utf8TextFile.ReplaceSource(file, bytes, candidate);
    }

    /// <summary>The file's configuration with the setting added, and whether it had an AppSettings section.</summary>
    private static (JsonNode Expected, bool HasSection)? WithSetting(string text)
    {
        JsonNode? root;
        try
        {
            root = JsonNode.Parse(text, documentOptions: _options);
        }
        catch (JsonException)
        {
            return null;
        }

        if (root is not JsonObject rootObject)
            return null;

        var sectionKey = rootObject
            .Select(p => p.Key)
            .FirstOrDefault(k => k.Equals(SectionName, StringComparison.OrdinalIgnoreCase));
        if (sectionKey is null)
        {
            rootObject.Insert(0, SectionName, new JsonObject { [SettingName] = false });
            return (rootObject, false);
        }

        if (rootObject[sectionKey] is not JsonObject section)
            return null;

        section.Insert(0, SettingName, false);
        return (rootObject, true);
    }

    /// <summary>
    /// The text with the setting's line inserted, indented like its neighbors, or null when the opening line of the
    /// section (or of the file) is not on a line of its own.
    /// </summary>
    private static string? InsertLines(string text, bool hasSection)
    {
        var lineEnd = text.Contains("\r\n", StringComparison.Ordinal) ? "\r" : "";
        var lines = text.Split('\n').ToList();
        var start = hasSection
            ? lines.FindIndex(line => SectionStartLine().IsMatch(line.TrimEnd('\r')))
            : lines.FindIndex(line => !IsBlankOrComment(line));
        if (start < 0 || (!hasSection && lines[start].Trim() != "{"))
            return null;

        var next = lines.FindIndex(start + 1, line => !IsBlankOrComment(line));
        if (next < 0)
            return null;

        var closesObject = lines[next].TrimStart().StartsWith('}');
        var comma = closesObject ? "" : ",";
        var openingIndent = Indent(lines[start]);
        if (hasSection)
        {
            var unit = openingIndent.Length > 0 ? openingIndent : "  ";
            var indent = closesObject ? openingIndent + unit : Indent(lines[next]);
            lines.Insert(start + 1, $"{indent}\"{SettingName}\": false{comma}{lineEnd}");
        }
        else
        {
            var indent = closesObject || Indent(lines[next]).Length == 0 ? "  " : Indent(lines[next]);
            lines.InsertRange(
                start + 1,
                [
                    $"{indent}\"{SectionName}\": {{{lineEnd}",
                    $"{indent}{indent}\"{SettingName}\": false{lineEnd}",
                    $"{indent}}}{comma}{lineEnd}",
                ]
            );
        }

        return string.Join('\n', lines);
    }

    private static bool IsBlankOrComment(string line) =>
        string.IsNullOrWhiteSpace(line) || line.TrimStart().StartsWith("//", StringComparison.Ordinal);

    private static string Indent(string line) => line[..(line.Length - line.TrimStart().Length)];

    /// <summary>
    /// Whether hiding the component removes data: it binds data itself, or one of its children (followed
    /// through nested containers) does. A child with <c>removeWhenHidden: false</c> is not hidden by its parent.
    /// </summary>
    private static bool RemovesBoundData(
        JsonObject component,
        IReadOnlyDictionary<string, JsonObject> componentsById,
        HashSet<string> visited
    ) =>
        HoldsData(component)
        || ChildIds(component)
            .Any(id =>
                visited.Add(id)
                && componentsById.TryGetValue(id, out var child)
                && !KeepsDataWhenHidden(child)
                && RemovesBoundData(child, componentsById, visited)
            );

    /// <summary>
    /// Whether hiding the component removes what it holds: data it binds, or the files of an upload, which go with
    /// a hidden upload whether or not it binds anything once v9 deletes them (#21591).
    /// </summary>
    private static bool HoldsData(JsonObject component) =>
        (component["dataModelBindings"] is JsonObject { Count: > 0 } || IsUpload(component))
        && !KeepsDataWhenHidden(component);

    private static bool IsUpload(JsonObject component) =>
        component["type"] is JsonValue type
        && type.TryGetValue<string>(out var name)
        && (
            name.Equals("FileUpload", StringComparison.OrdinalIgnoreCase)
            || name.Equals("ImageUpload", StringComparison.OrdinalIgnoreCase)
        );

    /// <summary>
    /// Options with a <c>checked</c> binding (Checkboxes or MultipleSelect with a group and
    /// <c>deletionStrategy: soft</c>) keep unchecked rows in the data; v9 counts those rows as hidden.
    /// </summary>
    private static bool KeepsUncheckedRows(JsonObject component) =>
        component["dataModelBindings"] is JsonObject bindings && bindings.ContainsKey("checked");

    private static bool KeepsDataWhenHidden(JsonObject component) =>
        component["removeWhenHidden"]?.GetValueKind() == JsonValueKind.False;

    /// <summary>A <c>hidden</c> or <c>hiddenRow</c> that is true or an expression; absent, null and false never hide.</summary>
    private static bool IsSet(JsonNode? value) => value is not null && value.GetValueKind() != JsonValueKind.False;

    private static string? IdOf(JsonObject component) =>
        component["id"] is JsonValue id && id.TryGetValue<string>(out var value) ? value : null;

    /// <summary>
    /// The ids a container refers to: <c>children</c> lists (groups, tabs, cards; a multi-page group prefixes
    /// them with <c>page:</c>) and grid cells' <c>component</c>.
    /// </summary>
    private static IEnumerable<string> ChildIds(JsonNode? node)
    {
        switch (node)
        {
            case JsonObject obj:
                foreach (var (name, value) in obj)
                {
                    if (name == "children" && value is JsonArray children)
                    {
                        foreach (var child in children.OfType<JsonValue>())
                        {
                            if (child.TryGetValue<string>(out var id))
                                yield return id[(id.IndexOf(':', StringComparison.Ordinal) + 1)..];
                        }
                    }
                    else if (name == "component" && value is JsonValue cell && cell.TryGetValue<string>(out var cellId))
                    {
                        yield return cellId;
                    }
                    else
                    {
                        foreach (var nested in ChildIds(value))
                            yield return nested;
                    }
                }
                break;
            case JsonArray array:
                foreach (var id in array.SelectMany(ChildIds))
                    yield return id;
                break;
        }
    }
}
