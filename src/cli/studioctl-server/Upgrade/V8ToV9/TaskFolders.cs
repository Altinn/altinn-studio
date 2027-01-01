using Altinn.Studio.Cli.Upgrade.Forms;
using Altinn.Studio.Common.Domain;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.Upgrade.V8ToV9;

/// <summary>
/// Moves the pages of each layout set to a folder of <c>App/ui</c> for each task it has, and deletes
/// <c>layout-sets.json</c>. v8 finds the pages of a task through the layout sets, and v9 in the folder named for the
/// task, with the data type they fill in as <c>defaultDataType</c> in its <c>Settings.json</c>. A subform, and a layout
/// set without tasks, keeps its folder. The settings of every page move from <c>uiSettings</c> to
/// <c>App/ui/Settings.json</c>.
/// </summary>
/// <remarks>
/// The move is whole or not at all: once <c>layout-sets.json</c> is gone, nothing tells which pages belonged to which
/// task. So it waits for the layout migrations to complete, since a person finishes their work in the folders as they
/// are, and it changes nothing while any layout set cannot be moved.
/// </remarks>
internal sealed class TaskFolders : IMigration
{
    // The migrations that leave work in the pages of a layout set to a person.
    private static readonly string[] _layoutWork =
    [
        "layouts.components",
        "layouts.ruleConfigurations",
        "layouts.organizationLookups",
        "layouts.bindingNames",
        "layouts.deprecatedProperties",
        "layouts.conditionalRendering",
        "layouts.calculations",
    ];

    private const string SubformType = "subform";
    private const string ReceiptType = "receipt";

    // The task a custom receipt is bound to, and the folder v9 finds it in
    private const string CustomReceiptTask = "CustomReceipt";

    /// <summary>The ID of the move, which the migrations that work in task folders follow.</summary>
    public const string MigrationId = "layouts.tasks";

    public string Id => MigrationId;
    public string Name => "Task folders";
    public string CleanMessage => "The app has no layout sets";

    public void Define(MigrationBuilder migration)
    {
        var layoutSets = migration.Edits(FormsAppFiles.LayoutSets);
        var rootFiles = migration.Reads(FormsAppFiles.UiRootFiles);
        var files = migration.Edits(FormsAppFiles.UiFolderFiles);
        var settings = migration.Edits(FormsAppFiles.UiFolderSettings);
        var global = migration.Edits(FormsAppFiles.UiSettings);
        var pages = migration.Reads(FormsAppFiles.Layouts);
        var metadata = migration.Reads(FormsAppFiles.Metadata);
        var process = migration.Reads(FormsAppFiles.Process);
        foreach (var id in _layoutWork)
            migration.Requires(id);
        migration.Runs(run =>
        {
            if (run.Open(layoutSets) is not { } mapping)
                return;
            var app = new UiFolders(run.Read(rootFiles), run.Open(files), run.Open(settings), run.Read(pages));
            var move = new Move(
                run,
                new Edits(files, settings, global),
                mapping,
                app,
                Bindings.Of(run.Read(metadata), run.Read(process))
            );
            if (move.Plan(run.Open(global)) is { } plan)
                move.Apply(plan);
        });
    }

    // A layout set as v8 reads it, and the folders v9 has its pages in.
    private sealed record Set(V8LayoutSet Read, bool IsSubform, ValueList<string> Destinations)
    {
        public string Id => Read.Id;
        public string? DataType => string.IsNullOrWhiteSpace(Read.DataType) ? null : Read.DataType;

        // The task the pages of a folder are for, or null for pages that no task shows by itself.
        public string? TaskOf(string folder) =>
            IsSubform || (Read.Tasks.Count == 0 && Read.Type == ReceiptType) ? null : folder;
    }

    // What the move declared to edit, to create files through.
    private sealed record Edits(
        RawEdit Files,
        FileSetEdit<FormsUiSettingsDocument> Settings,
        FileEdit<FormsUiSettingsDocument> Global
    );

    // What the move does, when nothing keeps it from being done.
    private sealed record Plan(ValueList<Set> Sets, V8UiSettings? Settings, OpenFile<FormsUiSettingsDocument>? Global);

    // The files of the folders of App/ui, by folder.
    private sealed class UiFolders
    {
        public UiFolders(
            ValueList<RawSource> rootFiles,
            ValueList<RawFile> files,
            ValueList<OpenFile<FormsUiSettingsDocument>> settings,
            ValueList<ReadFile<FormsLayoutDocument>> pages
        )
        {
            RootFiles = rootFiles.Select(file => file.Path.FileName).ToHashSet(StringComparer.Ordinal);
            Settings = settings.ToDictionary(file => UiPaths.Split(file.Path).Folder, StringComparer.Ordinal);
            var settingsPaths = settings.Select(file => file.Path).ToHashSet();
            Files = files
                .Where(file => !settingsPaths.Contains(file.Path))
                .GroupBy(file => UiPaths.Split(file.Path).Folder, StringComparer.Ordinal)
                .ToDictionary(folder => folder.Key, folder => folder.ToList(), StringComparer.Ordinal);
            Names = Files.Keys.Concat(Settings.Keys).ToHashSet(StringComparer.Ordinal);
            foreach (var page in pages)
            {
                WithPages.Add(UiPaths.Split(page.Path).Folder);
                foreach (var (_, component) in LayoutPages.Parsed(page.Document))
                {
                    if (component is V8Subform { LayoutSet: { } set })
                        Subforms.Add(set);
                }
            }
        }

        // The files directly in App/ui.
        public HashSet<string> RootFiles { get; }

        // The files of each folder that are moved as they are.
        public Dictionary<string, List<RawFile>> Files { get; }

        // The settings of each folder that has them.
        public Dictionary<string, OpenFile<FormsUiSettingsDocument>> Settings { get; }

        // The name of every folder.
        public HashSet<string> Names { get; }

        // The layout sets a subform list fills in its items with.
        public HashSet<string> Subforms { get; } = new(StringComparer.Ordinal);

        // The folders that have pages.
        public HashSet<string> WithPages { get; } = new(StringComparer.Ordinal);

        public bool HasNameIgnoringCase(string name) => Names.Contains(name, StringComparer.OrdinalIgnoreCase);

        public bool HasRootFileIgnoringCase(string name) => RootFiles.Contains(name, StringComparer.OrdinalIgnoreCase);

        public bool HasOtherGlobalSettings() =>
            RootFiles.Any(name =>
                name.Equals(AppPaths.TaskSettingsFileName, StringComparison.OrdinalIgnoreCase)
                && name != AppPaths.TaskSettingsFileName
            ) || HasNameIgnoringCase(AppPaths.TaskSettingsFileName);
    }

    // What the process and the application metadata say of what the pages of a task fill in.
    private sealed class Bindings(HashSet<string>? declared, Dictionary<string, string> taskTypes, AppPath? metadata)
    {
        public static Bindings Of(
            ReadFile<FormsApplicationMetadataDocument>? metadata,
            ReadFile<FormsProcessDocument>? process
        )
        {
            HashSet<string>? declared = null;
            if (metadata is not null)
            {
                var parser = new V8ApplicationMetadataParser(metadata.Document);
                declared = new HashSet<string>(StringComparer.Ordinal);
                foreach (var entry in metadata.Document.DataTypes)
                {
                    if (parser.TryParse(entry, out var dataType, out _))
                        declared.Add(dataType.Id);
                }
            }

            var types = new Dictionary<string, string>(StringComparer.Ordinal);
            if (process is not null)
            {
                var v9 = new V9ProcessParser(process.Document);
                foreach (var entry in process.Document.Tasks)
                {
                    if (v9.TryParse(entry, out var task, out _) && task.TaskType is { } type)
                        types.TryAdd(task.Id, type);
                }
            }
            return new Bindings(declared, types, metadata?.Path);
        }

        public AppPath Metadata => metadata ?? AppPath.Parse(AppPaths.Metadata);

        // Why the pages of a folder cannot be bound to the data type of their layout set in v9, or null when they can.
        // v9 shows a folder that has settings and pages as a form, whatever the type of its task, and a form needs a
        // data type.
        public string? Problem(Set set, string folder, string? dataType, bool shownAsForm)
        {
            var task = set.TaskOf(folder);
            var type = task is null ? null : taskTypes.GetValueOrDefault(task);
            bool? required = type is null ? null : V9BuiltInTaskTypes.RequiresDefaultDataType(type);
            if (dataType is null)
            {
                if (shownAsForm)
                    return "layouts.missingDataType";
                if (!set.IsSubform && (task is null || required is false))
                    return null;
                return type is not null && required is null ? "layouts.unknownTaskType" : "layouts.missingDataType";
            }

            if (declared is null)
                return type is not null && required is not false ? "layouts.metadataUnavailable" : null;
            return declared.Contains(dataType) ? null : "layouts.undeclaredDataType";
        }
    }

    private sealed class Move(
        MigrationRun run,
        Edits edits,
        OpenFile<FormsLayoutSetsDocument> mapping,
        UiFolders folders,
        Bindings bindings
    )
    {
        private readonly List<Finding> _left = [];

        // The layout sets as they are to move, or null when something is left to a person, who is told what.
        public Plan? Plan(OpenFile<FormsUiSettingsDocument>? global)
        {
            var parser = new V8LayoutSetsParser(mapping.Document);
            var read = new List<V8LayoutSet>();
            foreach (var entry in mapping.Document.Sets)
            {
                if (parser.TryParse(entry, out var set, out var problem))
                    read.Add(set);
                else
                    _left.Add(Finding.Unreadable(mapping.Path, problem));
            }
            if (!parser.TryParseUiSettings(out var settings, out var settingsProblem))
                _left.Add(Finding.Unreadable(mapping.Path, settingsProblem));
            if (read.Any(set => !IsFolderName(set.Id) || !set.Tasks.All(IsFolderName)))
                _left.Add(
                    Manual(
                        "layouts.invalidMapping",
                        $"Give each layout set and task in {mapping.Path} an id that can be the name of a folder.",
                        "sets"
                    )
                );
            if (_left.Count > 0)
                return Report();

            ValueList<Set> sets =
            [
                .. read.Select(set =>
                {
                    var subform =
                        folders.Subforms.Contains(set.Id)
                        || string.Equals(set.Type, SubformType, StringComparison.OrdinalIgnoreCase);
                    ValueList<string> tasks = [.. set.Tasks.Distinct(StringComparer.Ordinal)];
                    return new Set(set, subform, subform || tasks.Count == 0 ? [set.Id] : tasks);
                }),
            ];
            Collisions(sets);
            foreach (var set in sets)
            {
                foreach (var folder in set.Destinations)
                {
                    var dataType = set.DataType;
                    if (
                        dataType is null
                        && folder == set.Id
                        && folders.Settings.TryGetValue(folder, out var file)
                        && new V9UiSettingsParser(file.Document).TryParse(out var existing, out _)
                    )
                        dataType = existing.DefaultDataType;
                    // v9 shows the built-in receipt instead of a custom receipt without a data type
                    var receipt =
                        folder == CustomReceiptTask || (set.Read.Tasks.Count == 0 && set.Read.Type == ReceiptType);
                    if (receipt && dataType is null)
                        continue;
                    var shownAsForm =
                        folders.WithPages.Contains(set.Id)
                        && (folders.Settings.ContainsKey(set.Id) || set.Read.Type is { Length: > 0 });
                    if (bindings.Problem(set, folder, dataType, shownAsForm) is { } code)
                        _left.Add(Binding(code, set, folder, dataType));
                }
                if (SettingsConflict(set) is { } conflict)
                    _left.Add(conflict);
            }
            if (settings is not null && folders.HasOtherGlobalSettings())
                _left.Add(
                    Manual(
                        "layouts.settingsPathCollision",
                        $"Name the settings in {AppPaths.Ui} {AppPaths.TaskSettingsFileName}, as v9 reads them.",
                        "uiSettings"
                    )
                );
            else if (settings is not null && global is not null && !settings.SameAs(global.Document))
                _left.Add(
                    Manual(
                        "layouts.globalSettingsConflict",
                        $"Make {global.Path} say what uiSettings in {mapping.Path} says, which v9 reads from it.",
                        "uiSettings"
                    )
                );
            SubformTasks(sets);
            return _left.Count > 0 ? Report() : new Plan(sets, settings, global);
        }

        public void Apply(Plan plan)
        {
            foreach (var set in plan.Sets)
                Apply(set);
            if (plan.Settings is { } settings && plan.Global is null)
            {
                var created = run.Create(edits.Global, settings.Content);
                run.Report(
                    Finding.Changed(
                        "layouts.movedFolders",
                        $"Wrote uiSettings of {mapping.Path} to {created.Path}, where v9 reads them.",
                        [new Evidence(created.Path)]
                    )
                );
            }
            run.Delete(mapping);
            run.Report(
                Finding.Changed(
                    "layouts.movedFolders",
                    $"Deleted {mapping.Path}. v9 finds the pages of a task in the folder named for it.",
                    [new Evidence(mapping.Path)]
                )
            );
        }

        private Plan? Report()
        {
            foreach (var finding in _left)
                run.Report(finding);
            return null;
        }

        private void Apply(Set set)
        {
            var files = folders.Files.GetValueOrDefault(set.Id) ?? [];
            var settings = folders.Settings.GetValueOrDefault(set.Id);
            var copied = new List<string>();
            foreach (var folder in set.Destinations)
            {
                if (folder != set.Id)
                {
                    foreach (var file in files)
                        run.Create(edits.Files, Path(folder, file.Path), file.Bytes);
                    copied.Add(folder);
                }

                var target = folder == set.Id ? settings : null;
                if (
                    target is null
                    && (settings is not null || set.DataType is not null || set.Read.Type is { Length: > 0 })
                )
                    target = run.Create(
                        edits.Settings,
                        AppPath.Parse(AppPaths.TaskSettings(folder)),
                        settings?.Document.Content ?? FormsUiSettingsDocument.Empty
                    );
                if (target is not null)
                    Bind(set, target);
            }

            var retired = !set.Destinations.Contains(set.Id, StringComparer.Ordinal);
            if (retired)
            {
                foreach (var file in files)
                    run.Delete(file);
                if (settings is not null)
                    run.Delete(settings);
            }
            if (copied.Count > 0)
                run.Report(
                    Finding.Changed(
                        "layouts.movedFolders",
                        $"{(retired ? "Moved" : "Copied")} the pages of the layout set '{set.Id}' in "
                            + $"{AppPaths.Ui}/{set.Id} to the folder of {(copied.Count == 1 ? "the task" : "each of the tasks")} "
                            + $"{string.Join(", ", copied.Select(task => $"'{task}'"))}, where v9 finds them.",
                        [.. copied.Select(task => new Evidence(AppPath.Parse($"{AppPaths.Ui}/{task}")))]
                    )
                );
        }

        // Writes what the folder is for where its settings do not say it yet.
        private void Bind(Set set, OpenFile<FormsUiSettingsDocument> file)
        {
            // The settings of the layout set were read before the move was planned.
            var said = new V9UiSettingsParser(file.Document).TryParse(out var read, out _)
                ? read
                : throw new InvalidOperationException($"{file.Path} cannot be read.");
            var writer = new V9UiSettingsWriter(file.Edit);
            var wrote = new List<string>();
            if (set.DataType is { } dataType && said.DefaultDataType is null)
            {
                writer.SetDefaultDataType(dataType);
                wrote.Add($"defaultDataType '{dataType}'");
            }
            if (set.Read.Type is { Length: > 0 } type && said.Type is null)
            {
                writer.SetType(type);
                wrote.Add($"type '{type}'");
            }
            if (wrote.Count > 0)
                run.Report(
                    Finding.Changed(
                        "layouts.taskSettings",
                        $"Wrote {string.Join(" and ", wrote)} of the layout set '{set.Id}' in {file.Path}, where v9 "
                            + "reads them.",
                        [new Evidence(file.Path)]
                    )
                );
        }

        // The settings of the layout set that say otherwise than it does.
        private Finding? SettingsConflict(Set set)
        {
            if (folders.Settings.GetValueOrDefault(set.Id) is not { } file)
                return null;
            if (
                new V9UiSettingsParser(file.Document).TryParse(out var said, out _)
                && (said.DefaultDataType is null || set.DataType is null || said.DefaultDataType == set.DataType)
                && (said.Type is null || set.Read.Type is null || said.Type == set.Read.Type)
            )
                return null;
            return Manual(
                "layouts.settingsConflict",
                $"{file.Path} says another defaultDataType or type than the layout set '{set.Id}' in {mapping.Path}. "
                    + "Make them say the same.",
                set.Id,
                file.Path
            );
        }

        private void Collisions(ValueList<Set> sets)
        {
            var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var destinations = new Dictionary<string, Set>(StringComparer.OrdinalIgnoreCase);
            foreach (var set in sets)
            {
                if (!ids.Add(set.Id))
                    _left.Add(
                        Manual(
                            "layouts.duplicateLayoutSet",
                            $"Give each layout set named '{set.Id}' in {mapping.Path} an id of its own, also where "
                                + "case is ignored.",
                            set.Id
                        )
                    );
                if (!folders.Names.Contains(set.Id))
                    _left.Add(
                        folders.HasNameIgnoringCase(set.Id)
                            ? Manual(
                                "layouts.folderNameCollision",
                                $"Name the folder of the layout set '{set.Id}' in {AppPaths.Ui} as its id is written.",
                                set.Id
                            )
                            : Manual(
                                "layouts.missingFolder",
                                $"{AppPaths.Ui} has no folder for the layout set '{set.Id}'. Restore it, or remove the "
                                    + $"layout set from {mapping.Path}.",
                                set.Id
                            )
                    );
                if (
                    folders.Files.GetValueOrDefault(set.Id) is { } files
                    && files.Any(file => IsOtherSettings(file.Path))
                )
                    _left.Add(
                        Manual(
                            "layouts.settingsPathCollision",
                            $"Name the settings of the folder of the layout set '{set.Id}' {AppPaths.TaskSettingsFileName}, "
                                + "as v9 reads them.",
                            set.Id
                        )
                    );
            }

            foreach (var set in sets)
            {
                foreach (var folder in set.Destinations.Where(folder => folder != set.Id))
                {
                    if (destinations.TryGetValue(folder, out var other))
                        _left.Add(
                            Manual(
                                "layouts.duplicateDestination",
                                $"The layout sets '{other.Id}' and '{set.Id}' in {mapping.Path} both have the task "
                                    + $"'{folder}'. Give each task one layout set.",
                                set.Id
                            )
                        );
                    else if (ids.Contains(folder))
                        _left.Add(
                            Manual(
                                "layouts.sourceOverwrite",
                                $"The task '{folder}' of the layout set '{set.Id}' is named as another layout set, whose "
                                    + "folder its pages would go to. Rename one of them.",
                                set.Id
                            )
                        );
                    else if (folders.HasNameIgnoringCase(folder) || folders.HasRootFileIgnoringCase(folder))
                    {
                        var existing = folders.HasNameIgnoringCase(folder) ? "a folder" : "a file";
                        _left.Add(
                            Manual(
                                "layouts.destinationCollision",
                                $"{AppPaths.Ui} has {existing} named as the task '{folder}' of the layout set "
                                    + $"'{set.Id}', which the pages of the task go to in v9. Move it away.",
                                set.Id
                            )
                        );
                    }
                    destinations.TryAdd(folder, set);
                }
                foreach (var folder in set.Destinations.Where(folder => folder == set.Id))
                    destinations.TryAdd(folder, set);
            }
        }

        // A subform keeps its folder, so a task it was the only pages of has none in v9.
        private void SubformTasks(ValueList<Set> sets)
        {
            var remaining = folders
                .Names.Where(name => !sets.Any(set => set.Id == name && !set.Destinations.Contains(name)))
                .Concat(sets.SelectMany(set => set.Destinations))
                .ToHashSet(StringComparer.Ordinal);
            foreach (var set in sets.Where(set => set.IsSubform))
            {
                foreach (var task in set.Read.Tasks.Where(task => !remaining.Contains(task)))
                    _left.Add(
                        Manual(
                            "layouts.subformTask",
                            $"The layout set '{set.Id}' is a subform, which v9 shows only in a subform list. To show "
                                + $"its pages for the task '{task}', copy {AppPaths.Ui}/{set.Id} to {AppPaths.Ui}/{task}"
                                + (
                                    set.Read.Type is null ? "." : " and remove type from the Settings.json of the copy."
                                ),
                            set.Id
                        )
                    );
            }
        }

        private Finding Binding(string code, Set set, string folder, string? dataType) =>
            code switch
            {
                "layouts.missingDataType" => Manual(
                    code,
                    $"The layout set '{set.Id}' in {mapping.Path} has no dataType, which the pages of '{folder}' need "
                        + "in v9. Name the data type they fill in.",
                    set.Id
                ),
                "layouts.unknownTaskType" => Manual(
                    code,
                    $"The layout set '{set.Id}' in {mapping.Path} has no dataType, and the type of the task "
                        + $"'{folder}' is not one of the app library. Name the data type its pages fill in, if any.",
                    set.Id
                ),
                "layouts.metadataUnavailable" => Manual(
                    code,
                    $"{bindings.Metadata} has no data types to check the dataType of the layout set '{set.Id}' "
                        + "against. Declare the data type.",
                    set.Id
                ),
                _ => Manual(
                    code,
                    $"Declare the data type '{dataType}' of the layout set '{set.Id}' in {bindings.Metadata}, or "
                        + $"correct the data type in {(set.DataType is null ? AppPaths.TaskSettings(folder) : mapping.Path.Value)}.",
                    set.Id
                ),
            };

        private Finding Manual(string code, string message, string symbol, AppPath? also = null) =>
            Finding.Manual(
                code,
                message,
                also is null
                    ? [new Evidence(mapping.Path, 0, symbol)]
                    : [new Evidence(mapping.Path, 0, symbol), new(also)]
            );

        // Whether an id can be the name of a folder on every system the app is checked out on, and is not the name
        // of a file of App/ui.
        private static bool IsFolderName(string id)
        {
            var stem = id.ToUpperInvariant().Split('.')[0].TrimEnd();
            return !string.IsNullOrWhiteSpace(id)
                && id is not "." and not ".."
                && !id.EndsWith('.')
                && !id.EndsWith(' ')
                && !id.Any(c => char.IsControl(c) || "/\\:*?\"<>|".Contains(c, StringComparison.Ordinal))
                && id.ToUpperInvariant() is not ".GIT" and not ".VS"
                && stem is not ("CON" or "PRN" or "AUX" or "NUL")
                && !(
                    stem.Length == 4
                    && (
                        stem.StartsWith("LPT", StringComparison.Ordinal)
                        || stem.StartsWith("COM", StringComparison.Ordinal)
                    )
                    && stem[3] is >= '1' and <= '9'
                )
                && !id.Equals(AppPaths.TaskSettingsFileName, StringComparison.OrdinalIgnoreCase)
                && !id.Equals(AppPaths.LayoutSetsFileName, StringComparison.OrdinalIgnoreCase);
        }

        private static bool IsOtherSettings(AppPath file)
        {
            var inFolder = UiPaths.Split(file).Relative;
            var first = inFolder.Split('/')[0];
            return first.Equals(AppPaths.TaskSettingsFileName, StringComparison.OrdinalIgnoreCase)
                && inFolder != AppPaths.TaskSettingsFileName;
        }

        private static AppPath Path(string folder, AppPath file) =>
            AppPath.Parse($"{AppPaths.Ui}/{folder}/{UiPaths.Split(file).Relative}");
    }
}
