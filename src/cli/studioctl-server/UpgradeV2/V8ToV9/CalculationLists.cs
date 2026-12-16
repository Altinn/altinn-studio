using Altinn.Studio.Cli.UpgradeV2.Forms;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.UpgradeV2.V8ToV9;

/// <summary>
/// v8 reads the calculations of a data model as an object keyed by the field each one sets. v9 reads them as a list of
/// items that each name their field, and does not start when a calculation file has an object, or no calculations.
/// A file is written as the list when every calculation in it can be carried, or not at all.
/// </summary>
internal sealed class CalculationLists : IMigration
{
    public string Id => "app.calculationLists";
    public string Name => "Calculation lists";
    public string CleanMessage => "No calculations keyed by field";

    public void Define(MigrationBuilder migration)
    {
        var calculations = migration.Edits(FormsAppFiles.Calculations);
        migration.Runs(run =>
        {
            foreach (var file in run.Open(calculations))
            {
                if (new V9CalculationsParser(file.Document).TryParseList(out _))
                    continue;

                var v8 = new V8CalculationsParser(file.Document);
                var carried = new List<(CalculationEntry Calculation, string Field)>();
                foreach (var calculation in file.Document.Calculations)
                {
                    if (!v8.TryParse(calculation, out var before, out _))
                        break; // the Calculations check reports it
                    carried.Add((calculation, before.Field));
                }

                if (carried.Count < file.Document.Calculations.Count)
                    continue;

                // v9 needs a field to set, and v8 has the name it is written under as its field.
                if (carried.Any(c => string.IsNullOrWhiteSpace(c.Field)))
                {
                    run.Report(NoField(file.Path));
                    continue;
                }

                if (
                    carried.FirstOrDefault(c => V9CalculationsParser.HasRepeatedField(c.Calculation)).Field is { } field
                )
                {
                    run.Report(RepeatedField(file.Path, field));
                    continue;
                }

                new V9CalculationsWriter(file.Edit).SetCalculations([.. carried]);
                run.Report(Written(file.Path));
            }
        });
    }

    private static Finding Written(AppPath path) =>
        Finding.Changed(
            "layouts.calculationList",
            $"Wrote the calculations in {path} as the list of field and expression that v9 reads",
            [new Evidence(path, Symbol: "calculations")]
        );

    private static Finding RepeatedField(AppPath path, string field) =>
        Finding.Manual(
            "layouts.calculationListProblems",
            $"The calculation for '{field}' in {path} has more than one 'field' property. Remove the duplicates and run the upgrade again.",
            [new Evidence(path, Symbol: field)]
        );

    private static Finding NoField(AppPath path) =>
        Finding.Manual(
            "layouts.calculationListProblems",
            $"Give every calculation in {path} the field it sets: one is written under an empty name, and v9 does not start with a calculation that has no field. Then run the upgrade again, or write the calculations as a list of {{ \"field\", \"expression\" }} items by hand.",
            [new Evidence(path, Symbol: "calculations")]
        );
}
