using Altinn.Studio.Cli.UpgradeV2.Forms;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.UpgradeV2.V8ToV9;

/// <summary>
/// Names the settings that told v8 where in the app its folders and files are. v9 reads every file where an app is
/// created with it, so a setting that says where v8 looked anyway can be deleted, and one that says something else
/// may mean that v9 does not find the app's files. Deciding that takes a look at the app, so the settings are left as
/// they are.
/// </summary>
internal sealed class ObsoletePathSettings : IMigration
{
    public string Id => "app.obsoletePathSettings";
    public string Name => "Settings for where the app's files are";
    public string CleanMessage => "No settings for where the app's files are";

    public void Define(MigrationBuilder migration)
    {
        var settings = migration.Reads(FormsAppFiles.AppSettings);
        migration.Runs(run =>
        {
            foreach (var file in run.Read(settings))
            {
                var parser = new AppSettingsParser(file.Document);
                foreach (var location in V8Settings.AppFileLocations)
                {
                    if (!parser.TryParse(location.Setting, out var value, out _) || value is null)
                        continue;

                    var key = location.Setting.Key;
                    var otherwise = location.Default.Length == 0 ? "the app's folder" : $"'{location.Default}'";
                    var where = new Evidence(file.Path, value.Range.Start.Line, key);
                    run.Report(
                        location.IsDefault(value.Value)
                            ? Finding.Info(
                                "settings.defaultPaths",
                                $"{key} in {file.Path} can be deleted: v9 does not read it, and it says where v9 looks.",
                                [where]
                            )
                            : Finding.Warning(
                                "settings.customPaths",
                                $"{key} in {file.Path} is '{value.Value}', where v8 took {otherwise} without it. v9 does not read it, and reads the app's files where an app is created with them. Check that the app's files are there, then delete the setting.",
                                [where]
                            )
                    );
                }
            }
        });
    }
}
