using System.Text.RegularExpressions;
using Altinn.Studio.Cli.UpgradeV2.Forms;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.UpgradeV2.V8ToV9;

/// <summary>
/// Writes in v9's way what components say with properties that v9 removed, and removes those that v9 does not take on
/// the type of a component. A button that starts an instance becomes one of that type. Fields of the data model mapped
/// to query parameters become expressions. A list's field shown in its summary is named by its binding.
/// </summary>
/// <remarks>
/// What cannot be written in v9's way without a choice is left as it is, for a person: a query parameter that is
/// already there or named twice, and a field that no binding of the list binds.
/// </remarks>
internal sealed partial class DeprecatedLayoutProperties : IMigration
{
    private const string Button = "Button";
    private const string InstantiationButton = "InstantiationButton";
    private const string Divider = "Divider";

    public string Id => "layouts.deprecatedProperties";
    public string Name => "Layout properties removed in v9";
    public string CleanMessage => "No component has properties that v9 removed";

    // The marker of a repeating group's row in a v8 path. An expression is resolved in the row of the component it is
    // on, so it has none.
    [GeneratedRegex(@"\[\{\d+\}\]", RegexOptions.CultureInvariant)]
    private static partial Regex RowMarker();

    public void Define(MigrationBuilder migration)
    {
        var pages = migration.Edits(FormsAppFiles.Layouts);
        migration.Runs(run =>
        {
            foreach (var page in run.Open(pages))
            {
                var parser = new V8LayoutParser(page.Document);
                var v8 = new V8LayoutWriter(page.Edit);
                var v9 = new V9LayoutWriter(page.Edit);
                foreach (var component in page.Document.Components)
                {
                    if (!parser.TryParse(component, out var read, out _) || read.RemovedInV9 is not { } removed)
                        continue;

                    var evidence = new Evidence(page.Path, component.Range.Start.Line, read.Id);
                    var changed = new List<string>();
                    var left = new List<string>();
                    var type = read.Type;
                    if (type == Button)
                    {
                        if (removed.ButtonMode == V8RemovedProperties.InstantiateMode)
                        {
                            v9.SetType(component, InstantiationButton);
                            v8.RemoveMode(component);
                            changed.Add($"made it an {InstantiationButton} in place of a {Button} with mode");
                            type = InstantiationButton;
                        }
                        else
                        {
                            if (removed.ButtonMode is not null)
                                RemovedProperty(changed, () => v8.RemoveMode(component), "mode");
                            if (removed.Mapping is not null)
                                RemovedProperty(changed, () => v8.RemoveMapping(component), "mapping");
                        }
                    }

                    if (type != Button && removed.Mapping is { } mapping)
                        ConvertMapping(v8, v9, component, mapping, changed, left);

                    if (removed.BindingToShowInSummary is { } summary)
                        ConvertSummaryField(v8, v9, component, summary, changed, left);

                    if (removed.HasRenderAsSummary)
                        RemovedProperty(changed, () => v8.RemoveRenderAsSummary(component), "renderAsSummary");
                    if (removed.HasForceShowInSummary)
                        RemovedProperty(changed, () => v8.RemoveForceShowInSummary(component), "forceShowInSummary");

                    if (removed.Texts.Count > 0)
                    {
                        if (type == Divider)
                            v8.RemoveTextResourceBindings(component);
                        else
                            v8.RemoveSummaryTitles(component);
                        changed.Add($"removed the texts {string.Join(" and ", removed.Texts)}");
                    }

                    if (changed.Count > 0)
                        run.Report(
                            Finding.Changed(
                                "layouts.removedProperties",
                                $"Changed '{read.Id}' in {page.Path} for v9: {string.Join("; ", changed)}.",
                                [evidence]
                            )
                        );
                    foreach (var reason in left)
                        run.Report(
                            Finding.Manual(
                                "layouts.deprecatedProperty",
                                $"The {type} '{read.Id}' in {page.Path} {reason}",
                                [evidence]
                            )
                        );
                }
            }
        });
    }

    private static void RemovedProperty(List<string> changed, Action remove, string name)
    {
        remove();
        changed.Add($"removed {name}");
    }

    private static void ConvertMapping(
        V8LayoutWriter v8,
        V9LayoutWriter v9,
        LayoutComponentEntry component,
        V8Mapping mapping,
        List<string> changed,
        List<string> left
    )
    {
        var target = mapping.Target;
        if (mapping.Fields.FirstOrDefault(field => field.Parameter is null) is { } unnamed)
        {
            left.Add(
                $"maps '{unnamed.Field}' to a query parameter whose name is not a text. The upgrade left `mapping`, "
                    + $"which v9 does not take. Write it as `{target}` by hand."
            );
            return;
        }

        var parameters = mapping.Fields.Select(field => field.Parameter ?? "").ToList();
        if (parameters.FirstOrDefault(mapping.Existing.Contains) is { } existing)
        {
            left.Add(
                $"has a `{target}` named '{existing}', and maps a field to that name in `mapping` too. "
                    + "The upgrade left `mapping`, which v9 does not take. Decide which to keep."
            );
            return;
        }

        if (
            parameters.GroupBy(name => name, StringComparer.Ordinal).FirstOrDefault(each => each.Count() > 1) is
            { } twice
        )
        {
            left.Add(
                $"maps more than one field to '{twice.Key}' in `mapping`. The upgrade left `mapping`, which v9 does "
                    + $"not take. Decide which field `{target}` gets."
            );
            return;
        }

        v8.RemoveMapping(component);
        var values = mapping
            .Fields.Select(field => (field.Parameter ?? "", RowMarker().Replace(field.Field, "")))
            .ToList();
        if (values.Count == 0)
        {
            changed.Add("removed mapping, which maps nothing");
            return;
        }

        if (mapping.Refetches)
            v9.AddRefetchDependencies(component, values);
        else
            v9.AddQueryParameters(component, values);
        changed.Add($"wrote mapping as {target}");
    }

    private static void ConvertSummaryField(
        V8LayoutWriter v8,
        V9LayoutWriter v9,
        LayoutComponentEntry component,
        V8SummaryField summary,
        List<string> changed,
        List<string> left
    )
    {
        if (summary.HasSummaryBinding)
        {
            v8.RemoveBindingToShowInSummary(component);
            changed.Add("removed bindingToShowInSummary, beside summaryBinding");
            return;
        }

        if (summary.BindingName is not { } binding)
        {
            left.Add(
                $"shows '{summary.Field}' in its summary, but none of its `dataModelBindings` binds that field. "
                    + "Set `summaryBinding` to the binding to show, and remove `bindingToShowInSummary`."
            );
            return;
        }

        v8.RemoveBindingToShowInSummary(component);
        v9.SetSummaryBinding(component, binding);
        changed.Add($"wrote bindingToShowInSummary as summaryBinding '{binding}'");
    }
}
