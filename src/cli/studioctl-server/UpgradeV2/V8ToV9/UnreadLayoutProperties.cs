using Altinn.Studio.Cli.UpgradeV2.Forms;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.UpgradeV2.V8ToV9;

/// <summary>
/// Removes from the layout pages what the app frontend has never read, in v8 or v9, and what v9 does not take: a hint
/// to the browser on a component with options, whether the summary is compact in an override of a summary, and on a
/// group that does not repeat, the texts of the add button and data model bindings. v8 showed such a component. Where
/// v9 checks the pages (LocalTest, TT02 and the preview in Altinn Studio), it shows a configuration error in its
/// place.
/// </summary>
/// <remarks>
/// The app library reads the data model bindings of a group when it removes the data of hidden components. So they
/// are removed only where the group cannot be hidden: where neither it, a component it is in, nor its page says when
/// it is hidden. Elsewhere they are left, and a person is told.
/// </remarks>
internal sealed class UnreadLayoutProperties : IMigration
{
    private static readonly string[] _addButtonTexts = ["add_button", "add_button_full"];

    public string Id => "layouts.unreadProperties";
    public string Name => "Properties the app frontend does not read";
    public string CleanMessage => "No component has properties that v9 does not take";

    public void Define(MigrationBuilder migration)
    {
        var pages = migration.Edits(FormsAppFiles.Layouts);
        migration.Runs(run =>
        {
            foreach (var page in run.Open(pages))
            {
                var v8 = new V8LayoutParser(page.Document);
                var v9 = new V9LayoutWriter(page.Edit);
                var components = page
                    .Document.Components.Select(entry =>
                        (Entry: entry, Read: v8.TryParse(entry, out var read, out _) ? read : null)
                    )
                    .ToArray();
                var readable = components.Select(component => component.Read).OfType<V8LayoutComponent>().ToArray();
                // A component that cannot be read may hold a group and say when it is hidden.
                var pageCanBeHidden =
                    !v8.TryParsePage(out var layoutPage, out _)
                    || layoutPage.CanBeHidden
                    || readable.Length < components.Length;
                foreach (var (entry, read) in components)
                {
                    if (read is null)
                        continue;

                    var evidence = new Evidence(page.Path, entry.Range.Start.Line, read.Id);
                    switch (read)
                    {
                        case V8OptionsComponent { HasAutocomplete: true }:
                            v9.RemoveAutocomplete(entry);
                            run.Report(
                                Finding.Changed(
                                    "layouts.autocomplete",
                                    $"Removed autocomplete from '{read.Id}' in {page.Path}, which the app frontend does not read on a {read.Type}.",
                                    [evidence]
                                )
                            );
                            break;
                        case V8Summary2 { OverridesSayCompact: true }:
                            v9.RemoveCompactFromOverrides(entry);
                            run.Report(
                                Finding.Changed(
                                    "layouts.overrideIsCompact",
                                    $"Removed isCompact from the overrides of '{read.Id}' in {page.Path}. The app frontend reads it only on the summary itself.",
                                    [evidence]
                                )
                            );
                            break;
                        case V8Group { Repeats: false } group:
                            var hidden = pageCanBeHidden || IsOrIsIn(group, readable);
                            RemoveFromGroup(run, page, v9, entry, group, hidden, evidence);
                            break;
                    }
                }
            }
        });
    }

    private static void RemoveFromGroup(
        MigrationRun run,
        OpenFile<FormsLayoutDocument> page,
        V9LayoutWriter v9,
        LayoutComponentEntry entry,
        V8Group group,
        bool canBeHidden,
        Evidence evidence
    )
    {
        var removed = _addButtonTexts.Where(group.TextResourceBindingNames.Contains).ToList();
        foreach (var text in removed)
            v9.RemoveTextResourceBinding(entry, text);

        if (group.HasDataModelBindings && !canBeHidden)
        {
            v9.RemoveDataModelBindings(entry);
            removed.Add("dataModelBindings");
        }

        if (removed.Count > 0)
            run.Report(
                Finding.Changed(
                    "layouts.groupProperties",
                    $"Removed {string.Join(", ", removed)} from the group '{group.Id}' in {page.Path}. Only a repeating group has them, and this one does not repeat.",
                    [evidence]
                )
            );

        if (group.HasDataModelBindings && canBeHidden)
            run.Report(
                Finding.Warning(
                    "layouts.groupDataModelBindings",
                    $"The group '{group.Id}' in {page.Path} has dataModelBindings, which a group that does not repeat may "
                        + "not have in v9. The upgrade left them, since the group can be hidden and the app may remove the "
                        + "bound data when it is. Remove them if the data of its components is enough.",
                    [evidence]
                )
            );
    }

    // Whether the group, or a component it is in on the page, says when it is hidden.
    private static bool IsOrIsIn(V8LayoutComponent group, V8LayoutComponent[] components)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var next = new Queue<V8LayoutComponent>([group]);
        while (next.TryDequeue(out var current))
        {
            if (!seen.Add(current.Id))
                continue;
            if (current.CanBeHidden)
                return true;
            foreach (var parent in components.Where(component => component.Children.Contains(current.Id)))
                next.Enqueue(parent);
        }

        return false;
    }
}
