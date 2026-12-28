using Altinn.Studio.Cli.Upgrade.Forms;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.Upgrade.V8ToV9;

/// <summary>
/// Removes the setting that a component shows that a field is optional, where it says to show it. v8 shows that only
/// when told to. v9 marks every field as required or optional, after the pattern of Designsystemet, and shows the
/// optional marker unless a component or the settings of the task or the app say not to.
/// </summary>
internal sealed class OptionalIndicators : IMigration
{
    public string Id => "layouts.optionalIndicators";
    public string Name => "Optional field markers";
    public string CleanMessage => "No component says to show the optional marker that v9 shows anyway";

    public void Define(MigrationBuilder migration)
    {
        var pages = migration.Edits(FormsAppFiles.Layouts);
        migration.Runs(run =>
        {
            var files = run.Open(pages);
            foreach (var (page, component, read, _, v9) in LayoutPages.V8(files))
            {
                if (read.OptionalIndicator != true)
                    continue;

                v9.FollowOptionalIndicatorSettings(component);
                run.Report(
                    Finding.Changed(
                        "layouts.markersRemoved",
                        $"Removed labelSettings.optionalIndicator from '{read.Id}' in {page.Path}. v9 shows the optional marker without it.",
                        [new Evidence(page.Path, component.Range.Start.Line, read.Id)]
                    )
                );
            }

            if (files.Count > 0)
                run.Report(
                    Finding.Info(
                        "layouts.markerDefaults",
                        "Following Designsystemet, required fields are now marked with a 'Må fylles ut' tag instead of '*', "
                            + "and fields that are not required are marked 'Valgfritt' by default. Set "
                            + "labelSettings.optionalIndicator to false on a component, or \"hideOptionalIndicator\": true "
                            + "in App/ui/Settings.json, to hide the optional marker, and \"requiredIndicatorStyle\": "
                            + "\"asterisk\" in App/ui/Settings.json to mark required fields with '*'."
                    )
                );
        });
    }
}
