using Altinn.Studio.Cli.UpgradeV2.Forms;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.UpgradeV2.V8ToV9;

/// <summary>
/// Makes every organisation lookup of the layout pages one that v9 shows, with the type and the names of the data
/// model bindings that v9 knows. A lookup that has a binding under more than one of its names is left to a person,
/// since only they know which is meant.
/// </summary>
internal sealed class OrganizationLookups : IMigration
{
    // The name v9 knows each binding by, and the names it had before.
    private static readonly (string Name, string[] OldNames)[] _bindings =
    [
        ("orgnr", ["organisation_lookup_orgnr", "organization_lookup_orgnr"]),
        ("name", ["organisation_lookup_name", "organization_lookup_name"]),
    ];

    public string Id => "layouts.organizationLookups";
    public string Name => "Organisation lookups";
    public string CleanMessage => "Every organisation lookup is one that v9 shows";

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
                    if (!v8.TryParse(component, out var read, out _) || read is not V8OrganisationLookup lookup)
                        continue;

                    var evidence = new Evidence(page.Path, component.Range.Start.Line, lookup.Id);
                    var conflicts = _bindings
                        .Select(binding =>
                            (
                                binding.Name,
                                Written: binding
                                    .OldNames.Append(binding.Name)
                                    .Where(lookup.DataModelBindingNames.Contains)
                                    .ToArray()
                            )
                        )
                        .Where(binding => binding.Written.Length > 1)
                        .ToArray();
                    if (conflicts.Length > 0)
                    {
                        foreach (var (name, written) in conflicts)
                            run.Report(BindingNames.Conflict(page.Path, lookup.Id, written, name, evidence));
                        continue;
                    }

                    if (lookup.Type == V8OrganisationLookup.OldType)
                    {
                        v9.SetType(component, V8OrganisationLookup.NewType);
                        run.Report(
                            Finding.Changed(
                                "layouts.organizationLookupType",
                                $"Changed the type of '{lookup.Id}' in {page.Path} from {V8OrganisationLookup.OldType} to {V8OrganisationLookup.NewType}.",
                                [evidence]
                            )
                        );
                    }

                    foreach (var (name, oldNames) in _bindings)
                    {
                        foreach (var oldName in oldNames.Where(lookup.DataModelBindingNames.Contains))
                        {
                            v9.RenameDataModelBinding(component, oldName, name);
                            run.Report(BindingNames.Renamed(page.Path, lookup.Id, oldName, name, evidence));
                        }
                    }
                }
            }
        });
    }
}
