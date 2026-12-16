using Altinn.Studio.Cli.UpgradeV2.Forms;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.UpgradeV2.V8ToV9;

/// <summary>
/// Leaves every component a person chooses among options in one source of options: the one the app frontend uses. It
/// has never read the others, but v9 reads the page in the app too each time a form opens, and the form does not open
/// when a component has more than one source, or <c>secure</c> beside another source than an id.
/// </summary>
/// <remarks>
/// A source that held something, such as a list of options that <c>source</c> took the place of, is removed with a
/// warning, so that a person can check that the source the app frontend used is the one they meant.
/// </remarks>
internal sealed class OptionSources : IMigration
{
    public string Id => "layouts.optionSources";
    public string Name => "Option sources";
    public string CleanMessage => "Every component with options has one source of them";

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
                    if (
                        !v8.TryParse(component, out var read, out _)
                        || read is not V8OptionsComponent { UsedSource: { } used } options
                    )
                        continue;

                    var removed = options.Sources.Where(source => source != used).ToArray();
                    // v9 opens a form that says secure is false beside another source, so that is left as written.
                    var secure = used != ComponentOptionSource.OptionsId && options.Secure == true;
                    if (removed.Length == 0 && !secure)
                        continue;

                    v9.SetOptionSource(component, used);
                    var evidence = new Evidence(page.Path, component.Range.Start.Line, options.Id);
                    var held = removed.Where(source => Holds(options, source)).ToArray();
                    var names = removed.Select(Written).Concat(secure ? ["secure"] : []);
                    run.Report(
                        held.Length > 0
                            ? Finding.Warning(
                                "layouts.optionSource",
                                $"'{options.Id}' in {page.Path} had both {Written(used)} and {string.Join(" and ", held.Select(Written))}. "
                                    + $"The app frontend used {Written(used)}, and v9 does not open a form with more than one source, "
                                    + $"so the upgrade removed {string.Join(" and ", held.Select(source => Described(options, source)))}. "
                                    + $"Check that {Written(used)} is the source you meant.",
                                [evidence]
                            )
                            : Finding.Changed(
                                "layouts.unusedOptionSource",
                                $"Removed {string.Join(" and ", names)} from '{options.Id}' in {page.Path}, which the app "
                                    + $"frontend did not use beside {Written(used)} and v9 does not open a form with.",
                                [evidence]
                            )
                    );
                }
            }
        });
    }

    private static bool Holds(V8OptionsComponent options, ComponentOptionSource source) =>
        source switch
        {
            ComponentOptionSource.OptionsId => options.OptionsId is { Length: > 0 },
            ComponentOptionSource.Options => options.OptionCount > 0,
            _ => true,
        };

    private static string Described(V8OptionsComponent options, ComponentOptionSource source) =>
        source switch
        {
            ComponentOptionSource.OptionsId => $"optionsId \"{options.OptionsId}\"",
            ComponentOptionSource.Options => $"options ({options.OptionCount} listed)",
            _ => Written(source),
        };

    private static string Written(ComponentOptionSource source) =>
        source switch
        {
            ComponentOptionSource.Source => "source",
            ComponentOptionSource.OptionsId => "optionsId",
            _ => "options",
        };
}
