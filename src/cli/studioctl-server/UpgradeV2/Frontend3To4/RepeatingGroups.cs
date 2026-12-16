using Altinn.Studio.Cli.UpgradeV2.Forms;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.UpgradeV2.Frontend3To4;

internal sealed class RepeatingGroups : IMigration
{
    public string Id => "layouts.repeatingGroups";
    public string Name => "Repeating groups";

    public void Define(MigrationBuilder migration)
    {
        var pages = migration.Edits(FormsAppFiles.LayoutSetPages);
        migration.Runs(run =>
        {
            foreach (var page in run.Open(pages))
            {
                var parser = new Frontend3LayoutParser(page.Document);
                var v3 = new Frontend3LayoutWriter(page.Edit);
                var v4 = new V8LayoutWriter(page.Edit);

                foreach (var component in parser.Components.OfType<Frontend3Group>())
                {
                    var entry = component.Entry;
                    if (component.Repeats != true)
                        continue;
                    v4.SetType(entry, "RepeatingGroup");
                    var evidence = LayoutComponents.At(page, component);
                    run.Report(Finding.Changed(Id, $"Changed '{component.Id}' to RepeatingGroup.", [evidence]));
                    if (!component.HasFilter)
                        continue;
                    v3.RemoveFilter(entry);
                    if (!component.HasHiddenRow && component.Conditions.Count > 0)
                        v4.SetHiddenRow(entry, HiddenRow(component));
                    string? warning = component switch
                    {
                        { HasHiddenRow: true } => "Kept the existing hiddenRow and removed the filter.",
                        { Conditions.Count: 0, InvalidConditions: 0 } => null,
                        { Conditions.Count: 0 } =>
                            "Removed the filter because none of its conditions could be converted to hiddenRow.",
                        { InvalidConditions: > 0 } => "Only part of the filter could be converted to hiddenRow.",
                        _ => "Converted the filter to hiddenRow.",
                    };
                    if (warning != null)
                        run.Report(
                            Finding.Warning(
                                "layouts.rowFilter",
                                $"'{component.Id}' in {page.Path}. {warning} Check which rows are visible.",
                                [evidence]
                            )
                        );
                }
            }
        });
    }

    // A row is hidden as soon as any field fails to match.
    private static FormsExpression HiddenRow(Frontend3Group group)
    {
        var conditions = group
            .Conditions.Select(pair => new FormsExpression.FunctionCall(
                "notEquals",
                [
                    new FormsExpression.FunctionCall("dataModel", [new FormsExpression.Text(pair.Key)]),
                    new FormsExpression.Text(pair.Value),
                ]
            ))
            .ToArray();
        return conditions.Length == 1 ? conditions[0] : new FormsExpression.FunctionCall("or", [.. conditions]);
    }
}
