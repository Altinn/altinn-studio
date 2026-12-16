using Altinn.Studio.Cli.UpgradeV2.Forms;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.UpgradeV2.V7ToV8;

internal sealed class HiddenDataPreview : IMigration
{
    public string Id => "app.settings";
    public string Name => "Hidden data and required validation";

    public void Define(MigrationBuilder migration)
    {
        var settings = migration.Edits(FormsAppFiles.AppSettings);
        migration.Runs(run =>
        {
            var files = run.Open(settings);
            if (files.Count == 0)
                run.Report(
                    Finding.Failed(
                        "checkout.missingSettings",
                        $"No {AppPaths.AppSettingsFilePattern} files found in {AppPaths.App}."
                    )
                );

            foreach (var file in files)
            {
                var read = new AppSettingsParser(file.Document);
                var preview = V7Settings.RemoveHiddenDataPreview;
                if (!read.TryParseBooleanLiteral(preview, out var flag, out var problem))
                {
                    run.Report(
                        Finding.Warning(
                            "settings.invalidPreview",
                            $"Expected a single boolean for {preview.Key} in {file.Path}. Left it unchanged.",
                            [new Evidence(file.Path, problem.Range.Start.Line, preview.Key)]
                        )
                    );
                    continue;
                }
                if (flag is not { } value)
                    continue;

                var write = new AppSettingsWriter(file.Document, file.Edit);
                read.TryFindSection("AppSettings", out var section);
                foreach (var setting in new[] { V8Settings.RemoveHiddenData, V8Settings.RequiredValidation })
                {
                    var where = new Evidence(file.Path, Symbol: setting.Key);
                    if (read.IsConfigured(setting) || section?.HasKey(setting.Key.Split(':')[1]) == true)
                        run.Report(
                            Finding.Warning(
                                "settings.alreadySet",
                                $"Kept the existing {setting.Key} in {file.Path}. The preview setting would set it to {value}.",
                                [where]
                            )
                        );
                    else if (write.TrySet(setting, value))
                        run.Report(
                            Finding.Changed(
                                "settings.previewValue",
                                $"Set {setting.Key} to {value} in {file.Path}.",
                                [where]
                            )
                        );
                    else
                        run.Report(
                            Finding.Failed(
                                "settings.cannotSet",
                                $"Could not set {setting.Key} in {file.Path}. Check the AppSettings section.",
                                [where]
                            )
                        );
                }
                write.Remove(preview);
                run.Report(
                    Finding.Changed(
                        "settings.removed",
                        $"Removed {preview.Key} from {file.Path}.",
                        [new Evidence(file.Path, Symbol: preview.Key)]
                    )
                );
            }
        });
    }
}
