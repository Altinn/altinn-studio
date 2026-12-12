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
    private const string Mapping = AppPaths.LayoutSetsFileName;
    private const string Settings = AppPaths.TaskSettingsFileName;
    private static readonly JsonSerializerOptions _jsonOptions = new() { WriteIndented = true };

    private readonly V9UiBindings _bindings;
    private readonly Dictionary<string, Dictionary<string, byte[]>> _folders = new(StringComparer.Ordinal);
    private readonly List<DocumentEdit> _edits = [];
    private readonly List<UpgradeFinding> _issues = [];
    private readonly List<UpgradeFinding> _missingBindings = [];
    private readonly List<LayoutPageCopy> _pageCopies = [];
    private int _copies;
    private int _renames;

    private LayoutSetMigration(UiFiles files, V9UiBindings bindings)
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

    internal static LayoutSetPlan Plan(UiFiles files, V9UiBindings bindings)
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

    private static bool IsLayout(string path)
    {
        int separator = path.IndexOf('/');
        return separator >= 0 && LayoutPageTransfer.IsPage(path[(separator + 1)..]);
    }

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
            return LayoutSetPlan.Blocked([.. _issues, .. _missingBindings]);

        // An automatic PDF already depends on the UI at its task ID. The directory mapping is
        // known even if a binding is missing. Retain the originals until every task has a model.
        if (_missingBindings.Count > 0)
            return new LayoutSetPlan
            {
                Edits = _edits,
                Findings = _missingBindings,
                Transfers = LayoutPageTransfer.From(_pageCopies, _ => false),
            };

        // Retire source documents last. If interrupted before this point, a compatible partial
        // destination is safe to complete on the next run.
        foreach (var id in retired)
        {
            foreach (var (path, content) in _folders[id])
                _edits.Add(new DocumentEdit($"{id}/{path}", content, null));
        }
        _edits.Add(new DocumentEdit(Mapping, files[Mapping], null));
        var removed = _edits
            .Where(edit => edit.Proposed is null)
            .Select(edit => $"{AppPaths.Ui}/{edit.Path}")
            .ToHashSet(StringComparer.Ordinal);
        return new LayoutSetPlan
        {
            Edits = _edits,
            RetiredFolders = retired,
            Transfers = LayoutPageTransfer.From(_pageCopies, removed.Contains),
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

        if (!PlanSettings(set, id, source?.GetValueOrDefault(Settings), target?.GetValueOrDefault(Settings)))
            return;

        if (set.Id != id && source is not null)
        {
            foreach (var (path, bytes) in source)
            {
                if (path == Settings)
                    continue;

                bool existing = target?.ContainsKey(path) == true;
                if (!existing)
                    _edits.Add(new DocumentEdit($"{id}/{path}", null, bytes));
                if (LayoutPageTransfer.IsPage(path))
                    _pageCopies.Add(
                        new LayoutPageCopy($"{AppPaths.Ui}/{set.Id}/{path}", $"{AppPaths.Ui}/{id}/{path}", existing)
                    );
            }
            if (set.Destinations.Count == 1)
                _renames++;
            else
                _copies++;
        }
    }

    private static bool CanResumeCopy(UiFiles source, UiFiles target) =>
        target.All(file =>
            file.Key == Settings
            || source.TryGetValue(file.Key, out var original) && original.AsSpan().SequenceEqual(file.Value)
        );

    private bool PlanSettings(LayoutSet set, string id, byte[]? source, byte[]? target)
    {
        var taskId = set.IsSubform || (set.Tasks.Count == 0 && set.Type == "receipt") ? null : id;
        V9TaskSettingsEdit Bind(byte[]? bytes) =>
            V9TaskSettingsEdit.CarryForwardDefaultDataType(
                _bindings,
                taskId,
                set.DataType,
                bytes is null ? default(ReadOnlyMemory<byte>?) : new ReadOnlyMemory<byte>(bytes),
                set.Type
            );

        var current = target ?? source;
        var edit = Bind(current);
        if (edit is V9TaskSettingsEdit.InvalidBinding { Issue: V9UiBindingIssue.MissingDataType } missing)
        {
            // A missing binding is not permission to invent one. Only copy the original settings
            // verbatim, and never overwrite a destination that has already diverged.
            _missingBindings.Add(LayoutFindings.Binding(_bindings, id, set, missing.Issue));
            if (source is not null && target is null)
                _edits.Add(new DocumentEdit($"{id}/{Settings}", null, source));
            else if (source is not null && !source.AsSpan().SequenceEqual(target))
                _issues.Add(LayoutFindings.SettingsConflict(id, set, id));
            return true;
        }
        if (edit is V9TaskSettingsEdit.InvalidBinding binding)
        {
            _issues.Add(LayoutFindings.Binding(_bindings, id, set, binding.Issue));
            return false;
        }
        if (edit is V9TaskSettingsEdit.Conflict)
        {
            _issues.Add(LayoutFindings.SettingsConflict(id, set, target is null ? set.Id : id));
            return false;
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
                || !expected.AsSpan().SequenceEqual(proposed)
            )
            {
                _issues.Add(LayoutFindings.SettingsConflict(id, set, id));
                return false;
            }
        }
        if (proposed is not null && (target is null || !target.AsSpan().SequenceEqual(proposed)))
            _edits.Add(new DocumentEdit($"{id}/{Settings}", target, proposed));
        return true;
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
    public ValueList<LayoutPageTransfer> Transfers { get; init; }
    public IReadOnlyList<string> RetiredFolders { get; init; } = [];
    public IReadOnlyList<UpgradeFinding> Findings { get; init; } = [];
    public bool LayoutSetsDeleted { get; init; }
    public int MigratedFolderCount { get; init; }
    public int RenamedFolderCount { get; init; }
    public int CopiedFolderCount { get; init; }
    public int DeletedSourceFolderCount => RetiredFolders.Count;
    public bool MigratedGlobalSettings { get; init; }
}
