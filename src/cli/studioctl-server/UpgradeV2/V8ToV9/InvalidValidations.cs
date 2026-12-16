using Altinn.Studio.Cli.UpgradeV2.Forms;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.UpgradeV2.V8ToV9;

/// <summary>
/// Makes every list of validations to show on the layout pages that shows those of the schema show input that cannot
/// be saved too, as v8 did. v8 shows such input, letters in a number field for one, as a validation of the schema. v9
/// has a type of its own for it, <c>Invalid</c>, and a list without it hides that input's error from a person.
/// </summary>
internal sealed class InvalidValidations : IMigration
{
    public string Id => "layouts.invalidValidations";
    public string Name => "Invalid input validation lists";
    public string CleanMessage =>
        "Every list that shows the validations of the schema shows input that cannot be saved";

    public void Define(MigrationBuilder migration)
    {
        var pages = migration.Edits(FormsAppFiles.Layouts);
        migration.Runs(run =>
        {
            foreach (var page in run.Open(pages))
            {
                var v8 = new V8LayoutParser(page.Document);
                var v9 = new V9LayoutWriter(page.Edit);
                if (v8.TryParsePage(out var read, out _))
                    AddInvalid(run, page, v9, read.ValidationOnNavigation, "", "validationOnNavigation of the page");

                foreach (var component in page.Document.Components)
                {
                    if (!v8.TryParse(component, out var each, out _))
                        continue;

                    foreach (var (shown, where) in Lists(each))
                        AddInvalid(run, page, v9, shown, each.Id, $"{where} of '{each.Id}'");
                }
            }
        });
    }

    // Where the app frontend reads which validations to show on a component.
    private static IEnumerable<(V8ShownValidations? Shown, string Where)> Lists(V8LayoutComponent component)
    {
        yield return (component.ShowValidations, "showValidations");
        switch (component)
        {
            case V8RepeatingGroup group:
                yield return (group.ValidateOnSaveRow, "validateOnSaveRow");
                break;
            case V8NavigationButtons buttons:
                yield return (buttons.ValidateOnNext, "validateOnNext");
                yield return (buttons.ValidateOnPrevious, "validateOnPrevious");
                break;
            case V8NavigationBar bar:
                yield return (bar.ValidateOnForward, "validateOnForward");
                yield return (bar.ValidateOnBackward, "validateOnBackward");
                break;
            case V8CustomButton button:
                foreach (var action in button.ActionValidations)
                    yield return (action, "the validation of an action");
                break;
        }
    }

    private static void AddInvalid(
        MigrationRun run,
        OpenFile<FormsLayoutDocument> page,
        V9LayoutWriter v9,
        V8ShownValidations? shown,
        string symbol,
        string where
    ) => TryAddInvalid(run, page.Path, shown, v9.SetShownValidations, symbol, where);

    // Inserts Invalid right after Schema when Schema is listed without Invalid, matching v8's visibility of unparseable
    // input. Shared by layout pages and UI settings.
    internal static bool TryAddInvalid(
        MigrationRun run,
        AppPath path,
        V8ShownValidations? shown,
        Action<V8ShownValidations, IEnumerable<string>> write,
        string symbol,
        string where
    )
    {
        if (shown is null || shown.Types.Contains(V8ShownValidations.Invalid))
            return false;

        var types = shown.Types.ToList();
        int schema = types.IndexOf(V8ShownValidations.Schema);
        if (schema < 0)
            return false;

        types.Insert(schema + 1, V8ShownValidations.Invalid);
        write(shown, types);
        run.Report(
            Finding.Changed(
                "validation.addedInvalid",
                $"Added Invalid after Schema to {where} in {path}, so that v9 shows input that cannot be saved there as v8 did.",
                [new Evidence(path, shown.Range.Start.Line, symbol)]
            )
        );
        return true;
    }
}
