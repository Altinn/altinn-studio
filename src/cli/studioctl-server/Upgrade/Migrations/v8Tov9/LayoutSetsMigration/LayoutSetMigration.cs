using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Altinn.Studio.Common.Domain;
using Altinn.Studio.Common.Domain.App;
using UiFiles = System.Collections.Generic.IReadOnlyDictionary<string, byte[]>;

namespace Altinn.Studio.Cli.Upgrade.v8Tov9.LayoutSetsMigration;

/// <summary>
/// Plans a transition from paths relative to App/ui. A missing model on one task does not prevent a
/// different task from getting its UI. Keep the original mapping and folders until every binding is known.
/// </summary>
internal sealed class LayoutSetMigration
{
    private const string Settings = AppPaths.TaskSettingsFileName;
    private static readonly JsonSerializerOptions _jsonOptions = new() { WriteIndented = true };

    private readonly string _uiDirectory;
    private readonly V9UiBindings _bindings;
    private readonly Dictionary<string, Dictionary<string, byte[]>> _folders = new(StringComparer.Ordinal);
    private readonly List<WorkspaceEdit> _edits = [];
    private readonly List<UpgradeFinding> _issues = [];
    private readonly List<UpgradeFinding> _pendingBindings = [];
    private readonly List<string> _verifiedTaskFolders = [];
    private int _copies;
    private int _renames;

    private LayoutSetMigration(string uiDirectory, UiFiles files, V9UiBindings bindings)
    {
        _uiDirectory = uiDirectory;
        _bindings = bindings;
        foreach (var (file, bytes) in files)
        {
            int separator = file.IndexOf('/');
            if (separator < 0)
                continue;
            var folder = file[..separator];
            if (!_folders.TryGetValue(folder, out var contents))
            {
                contents = new(StringComparer.Ordinal);
                _folders.Add(folder, contents);
            }
            contents.Add(file[(separator + 1)..], bytes);
        }
    }

    private string UiPath(string relative) =>
        string.IsNullOrEmpty(_uiDirectory) ? relative : Path.Combine(_uiDirectory, relative);

    internal static LayoutSetPlan Plan(
        UiFiles files,
        V9UiBindings bindings,
        byte[]? layoutSets,
        string uiDirectory = ""
    )
    {
        if (layoutSets is null)
            return new LayoutSetPlan();
        if (
            !AppFileText.TryDecode(layoutSets, out var text, out _)
            || V8LayoutSets.Parse(text, out _) is not { } document
        )
            return LayoutSetPlan.Blocked([LayoutFindings.InvalidMapping()]);

        var subforms = LayoutSetReader.SubformReferences(
            files.Where(pair => IsLayout(pair.Key)).Select(pair => pair.Value)
        );
        var layouts = new List<LayoutSet>(document.Sets.Count);
        foreach (var set in document.Sets)
        {
            if (LayoutSetReader.PlanSet(set, subforms) is not { } layout)
                return LayoutSetPlan.Blocked([LayoutFindings.InvalidMapping()]);
            layouts.Add(layout);
        }

        // Only the global settings object needs the target writer's JSON representation.
        var global = document.UiSettingsJson is { } json
            ? JsonNode.Parse(json, documentOptions: AppJsonOptions.Document)?.AsObject()
            : null;
        return new LayoutSetMigration(uiDirectory, files, bindings).PlanFolders(files, layouts, global, layoutSets);
    }

    private static bool IsLayout(string path)
    {
        int separator = path.IndexOf('/');
        return separator >= 0
            && path[(separator + 1)..].Split('/') is [AppPaths.LayoutsFolderName, var name]
            && name.EndsWith(".json", StringComparison.OrdinalIgnoreCase);
    }

    private LayoutSetPlan PlanFolders(UiFiles files, List<LayoutSet> layouts, JsonObject? global, byte[] layoutSets)
    {
        var conflicts = FindCollisions(files, layouts);
        if (conflicts.Count > 0)
            return LayoutSetPlan.Blocked(conflicts);

        var retired = new List<string>();
        foreach (var layout in layouts)
        {
            var source = _folders.GetValueOrDefault(layout.Id);
            foreach (var id in layout.Destinations)
                PlanDestination(layout, id, source, _folders.GetValueOrDefault(id));

            if (source is null || layout.Destinations.Contains(layout.Id, StringComparer.Ordinal))
                continue;
            retired.Add(layout.Id);
        }

        if (global is { Count: > 0 })
            PlanGlobalSettings(files.GetValueOrDefault(Settings), global);

        var destinations = layouts.SelectMany(layout => layout.Destinations).ToHashSet(StringComparer.Ordinal);
        var remaining = _folders
            .Keys.Except(retired, StringComparer.Ordinal)
            .Concat(destinations)
            .ToHashSet(StringComparer.Ordinal);
        // A subform retains its own folder. If it was the only UI for a task, deleting
        // the mapping would erase the evidence a later run needs to flag the missing UI.
        foreach (var set in layouts.Where(set => set.IsSubform))
        {
            foreach (var task in set.Tasks.Where(task => !remaining.Contains(task)))
                _issues.Add(LayoutFindings.Subform(task, set));
        }

        if (_issues.Count > 0)
            return LayoutSetPlan.Blocked([.. _issues, .. _pendingBindings]);

        // Independent tasks can already use their copies. Keep the originals and the
        // mapping until every destination is ready, including on a resumed conversion.
        if (_pendingBindings.Count > 0)
            return new LayoutSetPlan
            {
                Edits = _edits,
                Findings = _pendingBindings,
                VerifiedTaskFolders = [.. _verifiedTaskFolders],
            };

        // Retire source documents last. If interrupted before this point, a compatible partial
        // destination is safe to complete on the next run.
        foreach (var id in retired)
        {
            foreach (var (path, content) in _folders[id])
                _edits.Add(WorkspaceEdit.Delete(UiPath($"{id}/{path}"), content));
        }
        _edits.Add(WorkspaceEdit.Delete(UiPath(AppPaths.LayoutSetsFileName), [.. layoutSets]));
        foreach (var id in retired)
            _edits.Add(WorkspaceEdit.DeleteDirectory(UiPath(id), recursive: true));
        return new LayoutSetPlan
        {
            Edits = _edits,
            LayoutSetsDeleted = true,
            MigratedFolderCount = destinations.Count,
            CopiedFolderCount = _copies,
            RenamedFolderCount = _renames,
            MigratedGlobalSettings = global is { Count: > 0 } && !files.ContainsKey(Settings),
        };
    }

    private List<UpgradeFinding> FindCollisions(UiFiles files, List<LayoutSet> layouts)
    {
        var sources = new Dictionary<string, LayoutSet>(StringComparer.OrdinalIgnoreCase);
        var destinations = new Dictionary<string, LayoutSet>(StringComparer.OrdinalIgnoreCase);
        var existing = _folders
            .Keys.Concat(files.Keys.Where(path => !path.Contains('/')))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var issues = new List<UpgradeFinding>();
        if (HasSettingsCollision(files))
            issues.Add(LayoutFindings.GlobalSettings());
        foreach (var (id, folder) in _folders)
        {
            if (HasSettingsCollision(folder))
                issues.Add(LayoutFindings.SettingsCollision(id));
        }
        foreach (var set in layouts)
        {
            if (existing.Contains(set.Id) && !_folders.ContainsKey(set.Id))
                issues.Add(LayoutFindings.FolderNameCollision(set));
            if (!sources.TryAdd(set.Id, set))
                issues.Add(LayoutFindings.DuplicateSource(sources[set.Id], set));
        }

        foreach (var set in layouts)
        {
            foreach (var id in set.Destinations)
            {
                if (!destinations.TryAdd(id, set))
                    issues.Add(LayoutFindings.DuplicateDestination(id, destinations[id], set));
                else if (set.Id != id && sources.TryGetValue(id, out var other))
                    issues.Add(LayoutFindings.SourceOverwrite(id, set, other));
                else if (set.Id != id && existing.Contains(id) && !_folders.ContainsKey(id))
                    issues.Add(LayoutFindings.DestinationCollision(id, set));
            }
        }
        return issues;
    }

    private static bool HasSettingsCollision(UiFiles files) =>
        files.Keys.Any(path =>
            (path != Settings && path.Equals(Settings, StringComparison.OrdinalIgnoreCase))
            || path.StartsWith(Settings + "/", StringComparison.OrdinalIgnoreCase)
        );

    private void PlanDestination(LayoutSet set, string id, UiFiles? source, UiFiles? target)
    {
        if (source is null && target is null)
        {
            _issues.Add(LayoutFindings.MissingFolder(id, set));
            return;
        }
        if (set.Id != id && source is not null && target is not null && !CanResumeCopy(source, target))
        {
            _issues.Add(LayoutFindings.ConflictingContents(id, set));
            return;
        }

        int before = _edits.Count;
        var binding = PlanSettings(set, id, source?.GetValueOrDefault(Settings), target?.GetValueOrDefault(Settings));
        if (binding == Binding.Blocked)
            return;

        if (set.Id != id && source is not null)
        {
            foreach (var (path, bytes) in source)
            {
                if (path == Settings)
                    continue;

                bool existing = target?.ContainsKey(path) == true;
                if (!existing)
                    _edits.Add(WorkspaceEdit.Create(UiPath($"{id}/{path}"), bytes));
            }
            if (set.Destinations.Count == 1)
                _renames++;
            else
                _copies++;
        }

        // A later rule may use the folder only when the current bytes already satisfy this
        // transition. A proposed copy or repair is not evidence about the files on disk.
        if (binding == Binding.BoundTask && target is not null && _edits.Count == before)
            _verifiedTaskFolders.Add(id);
    }

    private static bool CanResumeCopy(UiFiles source, UiFiles target) =>
        target.All(file =>
            file.Key == Settings
            || source.TryGetValue(file.Key, out var original) && original.AsSpan().SequenceEqual(file.Value)
        );

    private enum Binding
    {
        BoundTask,
        Standalone,
        Missing,
        Blocked,
    }

    private Binding PlanSettings(LayoutSet set, string id, byte[]? source, byte[]? target)
    {
        var taskId = set.IsSubform || (set.Tasks.Count == 0 && set.Source.Type == "receipt") ? null : id;
        var dataType =
            string.IsNullOrWhiteSpace(set.Source.DataType) && target is not null
                ? V9TaskSettingsDocument.Parse(target)?.DefaultDataType ?? set.Source.DataType
                : set.Source.DataType;
        V9TaskSettingsEdit Bind(byte[]? bytes)
        {
            if (set.IsSubform && string.IsNullOrWhiteSpace(dataType))
                return new V9TaskSettingsEdit.InvalidBinding(V9UiBindingIssue.MissingDataType);

            ReadOnlyMemory<byte>? content = null;
            if (bytes is not null)
                content = new ReadOnlyMemory<byte>(bytes);
            return V9TaskSettingsEdit.EnsureDefaultDataType(_bindings, taskId, dataType, content, set.Source.Type);
        }

        var current = target ?? source;
        var edit = Bind(current);
        if (edit is V9TaskSettingsEdit.InvalidBinding { Issue: V9UiBindingIssue.MissingDataType } missing)
        {
            // A missing binding is not permission to invent one. Only copy the original settings
            // verbatim, and never overwrite a destination that has already diverged.
            _pendingBindings.Add(LayoutFindings.Binding(_bindings, id, set, missing.Issue, dataType));
            if (source is not null && target is null)
                _edits.Add(WorkspaceEdit.Create(UiPath($"{id}/{Settings}"), source));
            else if (source is not null && !source.AsSpan().SequenceEqual(target))
                _issues.Add(LayoutFindings.SettingsConflict(id, set, id));
            return Binding.Missing;
        }
        if (edit is V9TaskSettingsEdit.InvalidBinding binding)
        {
            var finding = LayoutFindings.Binding(_bindings, id, set, binding.Issue, dataType);
            // A missing declaration or an unknown task concerns this destination only.
            // An unreadable process or metadata document invalidates the shared evidence.
            if (binding.Issue is V9UiBindingIssue.UndeclaredDataType or V9UiBindingIssue.UnknownTaskType)
                _pendingBindings.Add(finding);
            else
                _issues.Add(finding);
            return Binding.Blocked;
        }
        if (edit is V9TaskSettingsEdit.Conflict)
        {
            _issues.Add(LayoutFindings.SettingsConflict(id, set, target is null ? set.Id : id));
            return Binding.Blocked;
        }
        var proposed = edit is V9TaskSettingsEdit.Changed replacement ? FormatSettings(replacement) : current;
        // A resumed destination must still contain all unrelated source settings. Otherwise deleting
        // the old folder would silently discard the developer's changes.
        if (source is not null && target is not null && !ReferenceEquals(source, target))
        {
            var fromSource = Bind(source);
            var expected = fromSource is V9TaskSettingsEdit.Changed changed ? FormatSettings(changed) : source;
            if (
                fromSource is V9TaskSettingsEdit.Conflict or V9TaskSettingsEdit.InvalidBinding
                || proposed is null
                || !SettingsMatch(expected, proposed)
            )
            {
                _issues.Add(LayoutFindings.SettingsConflict(id, set, id));
                return Binding.Blocked;
            }
        }
        if (proposed is not null && (target is null || !target.AsSpan().SequenceEqual(proposed)))
            _edits.Add(
                target is null
                    ? WorkspaceEdit.Create(UiPath($"{id}/{Settings}"), proposed)
                    : WorkspaceEdit.Replace(UiPath($"{id}/{Settings}"), target, proposed)
            );
        return !set.IsSubform && set.Tasks.Count != 0 ? Binding.BoundTask : Binding.Standalone;
    }

    private static bool SettingsMatch(byte[] expected, byte[] proposed)
    {
        if (expected.AsSpan().SequenceEqual(proposed))
            return true;
        try
        {
            return LayoutSetReader.ReadObject(expected) is { } expectedObject
                && LayoutSetReader.ReadObject(proposed) is { } proposedObject
                && JsonNode.DeepEquals(NormalizeBindingKeys(expectedObject), NormalizeBindingKeys(proposedObject));
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static JsonObject NormalizeBindingKeys(JsonObject settings)
    {
        NormalizeRootKey(settings, "defaultDataType");
        NormalizeRootKey(settings, "type");
        return settings;
    }

    private static void NormalizeRootKey(JsonObject settings, string canonicalName)
    {
        foreach (var (key, _) in settings)
        {
            if (key != canonicalName && key.Equals(canonicalName, StringComparison.OrdinalIgnoreCase))
            {
                if (settings.ContainsKey(canonicalName))
                    return;
                var value = settings[key];
                settings.Remove(key);
                settings[canonicalName] = value;
                return;
            }
        }
    }

    // The v9 upgrader emits indented UTF-8 without a preamble for ordinary JSON.
    // Keep the lossless domain edit for comments and trailing commas.
    private static byte[] FormatSettings(V9TaskSettingsEdit.Changed replacement)
    {
        try
        {
            var content = replacement.Content;
            if (content.Span.StartsWith(Encoding.UTF8.Preamble))
                content = content[Encoding.UTF8.Preamble.Length..];
            using var settings = JsonDocument.Parse(content);
            return JsonSerializer.SerializeToUtf8Bytes(settings.RootElement, _jsonOptions);
        }
        catch (JsonException)
        {
            return replacement.Content.ToArray();
        }
    }

    private void PlanGlobalSettings(byte[]? existing, JsonObject global)
    {
        if (existing is null)
        {
            var proposed = JsonSerializer.SerializeToUtf8Bytes(global, _jsonOptions);
            _edits.Add(WorkspaceEdit.Create(UiPath(Settings), proposed));
            return;
        }
        try
        {
            if (JsonNode.DeepEquals(LayoutSetReader.ReadObject(existing), global))
                return;
        }
        catch (JsonException)
        {
            // Unreadable settings need the same manual reconciliation as divergent settings.
        }
        _issues.Add(LayoutFindings.GlobalSettings());
    }
}

internal sealed class LayoutSetPlan
{
    public static LayoutSetPlan Blocked(IReadOnlyList<UpgradeFinding> findings) => new() { Findings = findings };

    public IReadOnlyList<WorkspaceEdit> Edits { get; init; } = [];
    public IReadOnlyList<UpgradeFinding> Findings { get; init; } = [];

    /// <summary>Task folders already complete even though other bindings keep the v8 mapping in place.</summary>
    public ValueList<string> VerifiedTaskFolders { get; init; }
    public bool LayoutSetsDeleted { get; init; }
    public int MigratedFolderCount { get; init; }
    public int RenamedFolderCount { get; init; }
    public int CopiedFolderCount { get; init; }
    public int DeletedSourceFolderCount => Edits.OfType<WorkspaceEdit.DeleteEmptyDirectory>().Count();
    public bool MigratedGlobalSettings { get; init; }
}
