using Altinn.Studio.Cli.UpgradeV2.Forms;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.UpgradeV2.V8ToV9;

/// <summary>
/// Removes the settings v9 no longer reads because it always does what they turned on, or because the platform sets
/// them. An app that had one of the two switches off gets the behavior it had turned off, so the finding says what to
/// look at.
/// </summary>
internal sealed class ObsoleteSettings : IMigration
{
    public string Id => "app.settings";
    public string Name => "App settings";
    public string CleanMessage => "No obsolete settings";

    public void Define(MigrationBuilder migration)
    {
        var settings = migration.Edits(FormsAppFiles.AppSettings);
        migration.Runs(run =>
        {
            foreach (var file in run.Open(settings))
            {
                var parser = new AppSettingsParser(file.Document);
                var writer = new AppSettingsWriter(file.Document, file.Edit);

                if (writer.Remove(V8Settings.HostName))
                    run.Report(
                        Finding.Changed(
                            "settings.removed",
                            $"Removed {V8Settings.HostName.Key} from {file.Path}: the platform and studioctl set it.",
                            [new Evidence(file.Path, Symbol: V8Settings.HostName.Key)]
                        )
                    );

                RemoveSwitch(
                    V8Settings.JsonObjectInDataResponse,
                    "v9 always returns validation issues from the data API as JSON.",
                    "A client of the obsolete POST .../data?dataType= now gets a list of validation issues where it got a text."
                );
                RemoveSwitch(
                    V8Settings.EnforceDataTypeTaskId,
                    "v9 always refuses changes through the app APIs to a data type's data outside the tasks it is bound to.",
                    "If the app writes such data in another task, fix a data binding that points at another task's data model. If that task writes it on purpose, add the task to the data type's taskIds in applicationmetadata.json."
                );

                // A switch that was not on, or that says something else than on or off, turned off what v9 always
                // does.
                void RemoveSwitch(AppSetting<bool> setting, string inV9, string whenItWasOff)
                {
                    var on = parser.TryParse(setting, out var value, out _) && value is not { Value: false };
                    if (!writer.Remove(setting))
                        return;

                    var where = new Evidence(file.Path, value?.Range.Start.Line ?? 0, setting.Key);
                    run.Report(
                        on
                            ? Finding.Changed(
                                "settings.removed",
                                $"Removed {setting.Key} from {file.Path}: {inV9}",
                                [where]
                            )
                            : Finding.Changed(
                                "settings.review",
                                $"Removed {setting.Key} from {file.Path}, which did not have it on: {inV9} {whenItWasOff}",
                                [where]
                            )
                    );
                }
            }
        });
    }
}
