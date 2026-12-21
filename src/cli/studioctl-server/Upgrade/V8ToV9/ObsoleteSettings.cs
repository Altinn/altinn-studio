using Altinn.Studio.Cli.Upgrade.Forms;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.Upgrade.V8ToV9;

/// <summary>
/// Removes the settings v9 no longer reads because it always does what they turned on. An app that had one of them off
/// gets the behavior it had turned off, so the finding says what to look at. Also removes the address of the old PDF
/// service, which no version reads any more. <see cref="RuntimeSettings"/> removes the settings v9 takes from the
/// runtime.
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

                RemoveSwitch(
                    V8Settings.JsonObjectInDataResponse,
                    "always returns validation issues from the data API as JSON",
                    "A client of the obsolete POST .../data?dataType= now gets a list of validation issues instead of a text."
                );
                RemoveSwitch(
                    V8Settings.EnforceDataTypeTaskId,
                    "always refuses changes through the app APIs to a data type's data outside the tasks it is bound to",
                    "If the app writes such data in another task, fix a data binding that points at another task's data model, or, if that task writes it on purpose, add the task to the data type's taskIds in applicationmetadata.json."
                );

                // Whatever it says, nothing reads it, and the section it leaves empty goes with it.
                var pdf = V8Settings.ApiPdfEndpoint;
                _ = parser.TryParse(pdf, out var pdfValue, out _);
                if (writer.RemoveWithEmptiedSections([pdf]))
                    run.Report(
                        Finding.Changed(
                            "settings.unread",
                            $"Removed {pdf.Key} from {file.Path}: no version of the libraries reads it since the old PDF service was removed.",
                            [new Evidence(file.Path, pdfValue?.Range.Start.Line ?? 0, pdf.Key)]
                        )
                    );

                // A switch that was not on, or that says something else than on or off, turned off what v9 always
                // does.
                void RemoveSwitch(AppSetting<bool> setting, string inV9, string whenItWasOff)
                {
                    var on = parser.TryParse(setting, out var value, out _) && value is not { Value: false };
                    if (!writer.Remove(setting))
                    {
                        ReportKept(
                            setting.Key,
                            $"v9 no longer reads it and {inV9}",
                            setting == V8Settings.JsonObjectInDataResponse ? whenItWasOff : ""
                        );
                        return;
                    }

                    var where = new Evidence(file.Path, value?.Range.Start.Line ?? 0, setting.Key);
                    run.Report(
                        on
                            ? Finding.Changed(
                                "settings.removed",
                                $"Removed {setting.Key} from {file.Path}: v9 {inV9}.",
                                [where]
                            )
                            : Finding.Changed(
                                "settings.review",
                                $"Removed {setting.Key} from {file.Path}, which did not have it on: v9 {inV9}. {whenItWasOff}",
                                [where],
                                needsReview: true
                            )
                    );
                }

                // An object or array at the key can contain other settings. Only a scalar belongs to the switch.
                void ReportKept(string key, string reason, string advice)
                {
                    var separator = key.LastIndexOf(':');
                    if (
                        !parser.TryFindSection(key[..separator], out var section)
                        || !section.HasKey(key[(separator + 1)..])
                    )
                        return;

                    run.Report(
                        Finding.Warning(
                            "settings.remove",
                            $"Remove {key} from {file.Path.FileName}: {reason}, but it could not be removed automatically."
                                + (advice.Length == 0 ? "" : $" {advice}"),
                            [new Evidence(file.Path, Symbol: key)]
                        )
                    );
                }
            }
        });
    }
}
