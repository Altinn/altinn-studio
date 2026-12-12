using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Altinn.Studio.Common.AppEditing;
using Altinn.Studio.Common.Domain.App;
using UiFiles = System.Collections.Generic.IReadOnlyDictionary<string, byte[]>;

namespace Altinn.Studio.AppUpgrade.v8Tov9.LayoutSetsMigration;

/// <summary>
/// Plans one transition from paths relative to App/ui. No file is written while a decision is outstanding.
/// In particular, the old mapping remains the source of truth until every replacement can be produced.
/// </summary>
internal sealed class LayoutSetMigration
{
    private const string Mapping = TaskUiSettings.LayoutSetsFileName;
    private const string Settings = TaskUiSettings.SettingsFileName;
    private static readonly JsonSerializerOptions _jsonOptions = new() { WriteIndented = true };

    private readonly TaskBindings _bindings;
    private readonly Dictionary<string, Dictionary<string, byte[]>> _folders = new(StringComparer.Ordinal);
    private readonly List<DocumentEdit> _edits = [];
    private readonly List<UpgradeFinding> _issues = [];
    private bool _duplicateDataTypesBlockBinding;
    private int _copies;
    private int _renames;

    private LayoutSetMigration(UiFiles files, TaskBindings bindings)
    {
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

    internal static LayoutSetPlan Plan(UiFiles files, TaskBindings bindings)
    {
        if (!files.TryGetValue(Mapping, out var mapping))
            return new LayoutSetPlan();

        try
        {
            var parsed = LayoutSetReader.ReadObject(mapping);
            if (parsed?["sets"] is not JsonArray sets || parsed["uiSettings"] is not (null or JsonObject))
                return LayoutSetPlan.Blocked([LayoutFindings.InvalidMapping()]);

            var subforms = LayoutSetReader.SubformReferences(
                files.Where(pair => IsLayout(pair.Key)).Select(pair => pair.Value)
            );
            var layouts = new List<LayoutSet>(sets.Count);
            foreach (var item in sets)
            {
                if (LayoutSetReader.ReadSet(item, subforms) is not { } layout)
                    return LayoutSetPlan.Blocked([LayoutFindings.InvalidMapping()]);
                layouts.Add(layout);
            }
            return new LayoutSetMigration(files, bindings).PlanFolders(
                files,
                layouts,
                parsed["uiSettings"] as JsonObject
            );
        }
        catch (Exception ex) when (ex is JsonException or DecoderFallbackException)
        {
            return LayoutSetPlan.Blocked([LayoutFindings.InvalidMapping()]);
        }
    }

    private static bool IsLayout(string path) =>
        path.Split('/') is [_, "layouts", var name] && name.EndsWith(".json", StringComparison.OrdinalIgnoreCase);

    private LayoutSetPlan PlanFolders(UiFiles files, List<LayoutSet> layouts, JsonObject? global)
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

        // One metadata problem can block every task. Report each repeated ID once, with all its declarations.
        if (_duplicateDataTypesBlockBinding)
            _issues.AddRange(_bindings.DuplicateDataTypes.Select(LayoutFindings.DuplicateId));

        if (_issues.Count > 0)
            return LayoutSetPlan.Blocked(_issues);

        var destinations = layouts.SelectMany(layout => layout.Destinations).ToHashSet(StringComparer.Ordinal);
        var remaining = _folders
            .Keys.Except(retired, StringComparer.Ordinal)
            .Concat(destinations)
            .ToHashSet(StringComparer.Ordinal);
        var todos = layouts
            .Where(set => set.IsSubform)
            .SelectMany(set =>
                set.Tasks.Where(task => !remaining.Contains(task)).Select(task => LayoutFindings.Subform(task, set))
            )
            .ToList();

        // Retire source documents last. If interrupted before this point, a compatible partial
        // destination is safe to complete on the next run.
        foreach (var id in retired)
        {
            foreach (var (path, content) in _folders[id])
                _edits.Add(new DocumentEdit($"{id}/{path}", content, null));
        }
        _edits.Add(new DocumentEdit(Mapping, files[Mapping], null));
        return new LayoutSetPlan
        {
            Edits = _edits,
            RetiredFolders = retired,
            Findings = todos,
            MigratedFolderCount = destinations.Count,
            CopiedFolderCount = _copies,
            RenamedFolderCount = _renames,
            MigratedGlobalSettings = global is { Count: > 0 } && !files.ContainsKey(Settings),
        };
    }

    private List<UpgradeFinding> FindCollisions(UiFiles files, List<LayoutSet> layouts)
    {
        var sources = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var destinations = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var existing = _folders
            .Keys.Concat(files.Keys.Where(path => !path.Contains('/')))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var issues = new List<UpgradeFinding>();
        if (HasSettingsCollision(files))
            issues.Add(LayoutFindings.GlobalSettings());
        foreach (var (id, folder) in _folders)
        {
            if (HasSettingsCollision(folder))
                issues.Add(
                    LayoutFindings.Ambiguous(id, $"Resolve the spelling or folder collision at '{id}/{Settings}'.")
                );
        }
        foreach (var set in layouts)
        {
            if (existing.Contains(set.Id) && !_folders.ContainsKey(set.Id))
                issues.Add(
                    LayoutFindings.Ambiguous(set.Id, $"Check the spelling and casing of layout folder '{set.Id}'.")
                );
            if (!sources.Add(set.Id))
                issues.Add(LayoutFindings.Ambiguous(set.Id, $"Layout set '{set.Id}' is declared more than once."));
        }

        foreach (var set in layouts)
        {
            foreach (var id in set.Destinations)
            {
                if (!destinations.TryAdd(id, set.Id))
                    issues.Add(
                        LayoutFindings.Ambiguous(
                            id,
                            $"Layout sets '{destinations[id]}' and '{set.Id}' both map to task folder '{id}'. Consolidate or rename them and rerun the upgrade."
                        )
                    );
                else if (set.Id != id && sources.Contains(id))
                    issues.Add(
                        LayoutFindings.Ambiguous(
                            id,
                            $"Layout set '{set.Id}' would overwrite the source of another layout set. Rename one of the folders."
                        )
                    );
                else if (set.Id != id && existing.Contains(id) && !_folders.ContainsKey(id))
                    issues.Add(
                        LayoutFindings.Ambiguous(
                            id,
                            $"A file or a differently spelled folder already occupies '{id}'. Resolve the collision and rerun the upgrade."
                        )
                    );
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
            _issues.Add(
                LayoutFindings.Ambiguous(
                    id,
                    $"Restore layout folder '{set.Id}' or task folder '{id}' before rerunning the upgrade."
                )
            );
            return;
        }
        if (set.Id != id && source is not null)
        {
            if (target is not null && !CanResumeCopy(source, target))
            {
                _issues.Add(
                    LayoutFindings.Ambiguous(
                        id,
                        $"Layout set '{set.Id}' maps to task folder '{id}', but that folder already exists with different content. Reconcile the folders and rerun the upgrade."
                    )
                );
                return;
            }
            foreach (var (path, bytes) in source)
            {
                if (path != Settings && target?.ContainsKey(path) != true)
                    _edits.Add(new DocumentEdit($"{id}/{path}", null, bytes));
            }
            if (set.Destinations.Count == 1)
                _renames++;
            else
                _copies++;
        }

        PlanSettings(set, id, source?.GetValueOrDefault(Settings), target?.GetValueOrDefault(Settings));
    }

    private static bool CanResumeCopy(UiFiles source, UiFiles target) =>
        target.All(file =>
            file.Key == Settings
            || source.TryGetValue(file.Key, out var original) && original.AsSpan().SequenceEqual(file.Value)
        );

    private void PlanSettings(LayoutSet set, string id, byte[]? source, byte[]? target)
    {
        var taskId = set.IsSubform || (set.Tasks.Count == 0 && set.Type == "receipt") ? null : id;
        TaskSettings Bind(byte[]? bytes) =>
            TaskSettings.EnsureDefaultDataType(
                _bindings,
                taskId,
                set.DataType,
                bytes is null ? default(ReadOnlyMemory<byte>?) : new ReadOnlyMemory<byte>(bytes),
                set.Type
            );

        var current = target ?? source;
        var edit = Bind(current);
        if (edit is TaskSettings.InvalidBinding binding)
        {
            if (binding.Issue == TaskBindingIssue.DuplicateDataTypeId)
                _duplicateDataTypesBlockBinding = true;
            else
                _issues.Add(LayoutFindings.Binding(id, set.Id, binding.Issue));
            return;
        }
        if (edit is TaskSettings.Conflict)
        {
            _issues.Add(LayoutFindings.SettingsConflict(id, target is null ? set.Id : id));
            return;
        }
        var proposed = edit is TaskSettings.Changed replacement ? replacement.Content.ToArray() : current;
        // A resumed destination must still contain all unrelated source settings. Otherwise deleting
        // the old folder would silently discard the developer's changes.
        if (source is not null && target is not null && !ReferenceEquals(source, target))
        {
            var fromSource = Bind(source);
            var expected = fromSource is TaskSettings.Changed changed ? changed.Content.Span : source.AsSpan();
            if (fromSource is TaskSettings.Conflict or TaskSettings.InvalidBinding || !expected.SequenceEqual(proposed))
            {
                _issues.Add(LayoutFindings.SettingsConflict(id, id));
                return;
            }
        }
        if (proposed is not null && (target is null || !target.AsSpan().SequenceEqual(proposed)))
            _edits.Add(new DocumentEdit($"{id}/{Settings}", target, proposed));
    }

    private void PlanGlobalSettings(byte[]? existing, JsonObject global)
    {
        if (existing is null)
        {
            var proposed = JsonSerializer.SerializeToUtf8Bytes(global, _jsonOptions);
            _edits.Add(new DocumentEdit(Settings, null, proposed));
            return;
        }
        try
        {
            if (JsonNode.DeepEquals(LayoutSetReader.ReadObject(existing), global))
                return;
        }
        catch (Exception ex) when (ex is JsonException or DecoderFallbackException)
        {
            // Unreadable settings need the same manual reconciliation as divergent settings.
        }
        _issues.Add(LayoutFindings.GlobalSettings());
    }
}

internal sealed class LayoutSetPlan
{
    public static LayoutSetPlan Blocked(IReadOnlyList<UpgradeFinding> findings) => new() { Findings = findings };

    public IReadOnlyList<DocumentEdit> Edits { get; init; } = [];
    public IReadOnlyList<string> RetiredFolders { get; init; } = [];
    public IReadOnlyList<UpgradeFinding> Findings { get; init; } = [];
    public IReadOnlyList<string> Todos => [.. Findings.Where(f => f.Disposition is null).Select(f => f.Guidance)];
    public bool LayoutSetsDeleted => Edits.Count > 0;
    public int MigratedFolderCount { get; init; }
    public int RenamedFolderCount { get; init; }
    public int CopiedFolderCount { get; init; }
    public int DeletedSourceFolderCount => RetiredFolders.Count;
    public bool MigratedGlobalSettings { get; init; }
}
