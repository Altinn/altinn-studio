using Altinn.Studio.Cli.UpgradeV2.Forms;
using Altinn.Studio.Common.Domain;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.UpgradeV2.V8ToV9;

/// <summary>
/// Gives the data model bindings of every person lookup, and the texts of every repeating group, the names v9 knows
/// them by. v8 writes those names in snake case, and v9 in camel case. A component that has a binding under both
/// names is left to a person, since only they know which is meant.
/// </summary>
internal sealed class BindingNames : IMigration
{
    private static readonly Dictionary<string, string> _personLookup = new(StringComparer.Ordinal)
    {
        ["person_lookup_ssn"] = "ssn",
        ["person_lookup_name"] = "fullName",
        ["person_lookup_first_name"] = "firstName",
        ["person_lookup_middle_name"] = "middleName",
        ["person_lookup_last_name"] = "lastName",
    };

    private static readonly Dictionary<string, string> _repeatingGroup = new(StringComparer.Ordinal)
    {
        ["add_button_full"] = "addButtonFull",
        ["add_button"] = "addButton",
        ["save_button"] = "saveButton",
        ["save_and_next_button"] = "saveAndNextButton",
        ["edit_button_close"] = "editButtonClose",
        ["edit_button_open"] = "editButtonOpen",
        ["pagination_next_button"] = "paginationNextButton",
        ["pagination_back_button"] = "paginationBackButton",
        ["multipage_back_button"] = "multipageBackButton",
        ["multipage_next_button"] = "multipageNextButton",
    };

    public string Id => "layouts.bindingNames";
    public string Name => "Binding names";
    public string CleanMessage => "Every binding of a person lookup and a repeating group has the name v9 knows it by";

    public void Define(MigrationBuilder migration)
    {
        var pages = migration.Edits(FormsAppFiles.Layouts);
        migration.Runs(run =>
        {
            foreach (var page in run.Open(pages))
            {
                var v8 = new V8LayoutParser(page.Document);
                var v9 = new V9LayoutWriter(page.Edit);
                foreach (var component in page.Document.Components)
                {
                    if (!v8.TryParse(component, out var read, out _))
                        continue;

                    switch (read)
                    {
                        case V8PersonLookup person:
                            Rename(
                                run,
                                page,
                                component,
                                person.Id,
                                person.DataModelBindingNames,
                                _personLookup,
                                v9.RenameDataModelBinding
                            );
                            break;
                        case V8RepeatingGroup group:
                            Rename(
                                run,
                                page,
                                component,
                                group.Id,
                                group.TextResourceBindingNames,
                                _repeatingGroup,
                                v9.RenameTextResourceBinding
                            );
                            break;
                    }
                }
            }
        });
    }

    private static void Rename(
        MigrationRun run,
        OpenFile<FormsLayoutDocument> page,
        LayoutComponentEntry component,
        string id,
        ValueList<string> names,
        Dictionary<string, string> newNames,
        Action<LayoutComponentEntry, string, string> rename
    )
    {
        var evidence = new Evidence(page.Path, component.Range.Start.Line, id);
        var renamed = names.Where(newNames.ContainsKey).Select(name => (Name: name, NewName: newNames[name])).ToArray();
        var conflicts = renamed.Where(binding => names.Contains(binding.NewName)).ToArray();
        if (conflicts.Length > 0)
        {
            foreach (var (name, newName) in conflicts)
                run.Report(Conflict(page.Path, id, [name, newName], newName, evidence));
            return;
        }

        foreach (var (name, newName) in renamed)
        {
            rename(component, name, newName);
            run.Report(Renamed(page.Path, id, name, newName, evidence));
        }
    }

    internal static Finding Renamed(AppPath page, string id, string name, string newName, Evidence evidence) =>
        Finding.Changed(
            "layouts.bindingName",
            $"Renamed the binding {name} of '{id}' in {page} to {newName}, the name v9 knows it by.",
            [evidence]
        );

    internal static Finding Conflict(
        AppPath page,
        string id,
        IEnumerable<string> names,
        string newName,
        Evidence evidence
    ) =>
        Finding.Manual(
            "layouts.bindingConflict",
            $"'{id}' in {page} has a binding under more than one name: {string.Join(", ", names)}. Keep the one that "
                + $"is meant, under the name {newName} that v9 knows, and run the upgrade again.",
            [evidence]
        );
}
