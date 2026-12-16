using Altinn.Studio.Cli.UpgradeV2.Forms;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.UpgradeV2.V8ToV9;

/// <summary>
/// Makes every list of validations to show in UI <c>Settings.json</c> files that shows those of the schema show input
/// that cannot be saved too, as v8 did. Runs after <see cref="TaskFolders"/> and <see cref="SubformPdfConfig"/> so it
/// covers both task folder settings and the global <c>App/ui/Settings.json</c> moved out of <c>layout-sets.json</c>.
/// </summary>
internal sealed class InvalidValidationMasks : IMigration
{
    public string Id => "app.invalidValidationMasks";
    public string Name => "Invalid input validation lists";
    public string CleanMessage =>
        "Every list that shows the validations of the schema shows input that cannot be saved";

    public void Define(MigrationBuilder migration)
    {
        var folderSettings = migration.Edits(FormsAppFiles.UiFolderSettings);
        var globalSettings = migration.Edits(FormsAppFiles.UiSettings);
        migration.Runs(run =>
        {
            foreach (var file in run.Open(folderSettings))
            {
                var parser = new V9UiSettingsParser(file.Document);
                var writer = new V9UiSettingsWriter(file.Edit);
                if (parser.TryParsePagesShownValidations(out var shown, out _))
                    AddInvalid(run, file.Path, writer, shown, "pages.validationOnNavigation");
            }

            if (run.Open(globalSettings) is { } global)
            {
                var parser = new V9UiSettingsParser(global.Document);
                var writer = new V9UiSettingsWriter(global.Edit);
                if (parser.TryParseGlobalShownValidations(out var globalShown, out _))
                    AddInvalid(run, global.Path, writer, globalShown, "validationOnNavigation");
                if (parser.TryParsePagesShownValidations(out var pagesShown, out _))
                    AddInvalid(run, global.Path, writer, pagesShown, "pages.validationOnNavigation");
            }
        });
    }

    private static void AddInvalid(
        MigrationRun run,
        AppPath path,
        V9UiSettingsWriter writer,
        V8ShownValidations? shown,
        string where
    ) =>
        InvalidValidations.TryAddInvalid(run, path, shown, writer.SetShownValidations, "validationOnNavigation", where);
}
