using Altinn.Studio.Cli.UpgradeV2.Forms;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.UpgradeV2.V8ToV9;

/// <summary>
/// Removes <c>required</c> and <c>readOnly</c> from the components that v9 does not take them on. Where v9 checks the
/// pages, it shows an error in place of such a component.
/// </summary>
/// <remarks>
/// A file upload, a repeating group and a subform say in v9 how many items a person must add, and <c>required</c> said
/// something of that in v8. It is removed only when it says what the count says. Otherwise a person decides the count,
/// since the upgrade cannot tell which of the two the app meant. A subform takes its count from its data type in the
/// application metadata, which a v8 app finds through <c>layout-sets.json</c>. This migration does not read that file,
/// so it leaves every subform that says it is required, or not, to a person.
/// </remarks>
internal sealed class ComponentFormProperties : IMigration
{
    private const string Subform = "Subform";

    public string Id => "layouts.formProperties";
    public string Name => "Required and read-only on components that do not take them";
    public string CleanMessage => "No component has required or readOnly where v9 does not take it";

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
                    if (!v8.TryParse(component, out var read, out _) || read.FormProperties is not { } properties)
                        continue;

                    var evidence = new Evidence(page.Path, component.Range.Start.Line, read.Id);
                    var removed = new List<string>();
                    if (properties.Required is { } required)
                    {
                        if (Conflict(read.Type, required, properties.MinimumCount) is { } conflict)
                        {
                            run.Report(
                                Finding.Manual(
                                    "layouts.minimum",
                                    $"The {read.Type} '{read.Id}' in {page.Path} {conflict} The upgrade kept `required`, "
                                        + "which v9 does not take on it. Set the least number of items you mean, then remove `required`.",
                                    [evidence]
                                )
                            );
                        }
                        else
                        {
                            v9.RemoveRequired(component);
                            removed.Add("required");
                        }
                    }

                    if (properties.HasReadOnly)
                    {
                        v9.RemoveReadOnly(component);
                        removed.Add("readOnly");
                    }

                    if (removed.Count > 0)
                        run.Report(
                            Finding.Changed(
                                "layouts.formProperties",
                                $"Removed {string.Join(" and ", removed)} from the {read.Type} '{read.Id}' in {page.Path}, which v9 does not take on it.",
                                [evidence]
                            )
                        );
                }
            }
        });
    }

    // Why required cannot be removed without a person, or null when it can. What the app frontend does not read can
    // always go.
    private static string? Conflict(string type, V8Required required, V8MinimumCount? minimum)
    {
        if (required == V8Required.Other)
            return null;
        if (type == Subform)
            return "says whether it is required. v9 takes the least number of subforms from `minCount` of their data type in applicationmetadata.json.";
        if (minimum is null)
            return null;
        if (required == V8Required.Expression)
            return $"uses an expression for `required`. Check whether `{minimum.Name}` says the same.";
        if (minimum.Value is not { } count)
            return $"has a `{minimum.Name}` that cannot be compared to `required`.";
        var isRequired = required == V8Required.True;
        if (count > 0 == isRequired)
            return null;
        return $"says `required` is {(isRequired ? "true" : "false")}, but `{minimum.Name}` is {count}.";
    }
}
