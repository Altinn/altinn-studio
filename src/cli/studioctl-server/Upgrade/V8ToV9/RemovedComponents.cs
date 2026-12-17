using Altinn.Studio.Cli.Upgrade.Forms;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.Upgrade.V8ToV9;

/// <summary>
/// Says where the app uses a component that v9 does not have. Which component takes its place depends on where the
/// rows come from, so a person chooses it.
/// </summary>
internal sealed class RemovedComponents : IMigration
{
    private static readonly (string Type, string Replacement)[] _removed =
    [
        (
            "SimpleTable",
            "Use `RepeatingGroup` for rows in the data model. For rows from another source, such as an external API, "
                + "use `List` with `secure` set to `true` and an `IInstanceDataListProvider` in the app code."
        ),
        ("AddToList", "Use `RepeatingGroup`, which lets users add rows."),
    ];

    public string Id => "layouts.removedComponents";
    public string Name => "Removed components";
    public string CleanMessage => "The app uses no component that v9 does not have";

    public void Define(MigrationBuilder migration)
    {
        var pages = migration.Reads(FormsAppFiles.Layouts);
        migration.Runs(run =>
        {
            var components = run.Read(pages)
                .SelectMany(page =>
                    LayoutPages
                        .Parsed(page.Document)
                        .Select(parsed =>
                            (
                                parsed.Component.Type,
                                Where: new Evidence(page.Path, parsed.Entry.Range.Start.Line, parsed.Component.Id)
                            )
                        )
                )
                .ToArray();
            foreach (var (type, replacement) in _removed)
            {
                var used = components.Where(component => component.Type == type).Select(c => c.Where).ToArray();
                if (used.Length == 0)
                    continue;

                var places = used.GroupBy(where => where.Path)
                    .Select(page => $"{page.Key} ({string.Join(", ", page.Select(where => $"'{where.Symbol}'"))})");
                run.Report(
                    Finding.Manual(
                        "layouts.removedComponent",
                        $"v9 no longer has the component `{type}`: {string.Join(", ", places)}. {replacement}",
                        [.. used]
                    )
                );
            }
        });
    }
}
