using Altinn.Studio.Cli.UpgradeV2.Forms;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.UpgradeV2.V8ToV9;

/// <summary>
/// Makes every heading of the layout pages one that v9 shows. v9 knows the component as <c>Heading</c>, not as
/// <c>Header</c>, and requires it to have a size: where it checks the pages, it shows an error in place of a heading
/// without one. A heading without a size gets the size it has been shown at.
/// </summary>
internal sealed class Headings : IMigration
{
    public string Id => "layouts.headings";
    public string Name => "Headings";
    public string CleanMessage => "Every heading is one that v9 shows";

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
                    if (!v8.TryParse(component, out var read, out _))
                        continue;

                    if (read is V8Summary2 summary && summary.OverrideComponentTypes.Contains(V8Header.OldType))
                    {
                        v9.ReplaceOverrideComponentType(component, V8Header.OldType, V8Header.NewType);
                        run.Report(
                            Finding.Changed(
                                "layouts.headingType",
                                $"Changed componentType in the overrides of '{summary.Id}' in {page.Path} from {V8Header.OldType} to {V8Header.NewType}.",
                                [new Evidence(page.Path, component.Range.Start.Line, summary.Id)]
                            )
                        );
                        continue;
                    }

                    if (read is not V8Header heading)
                        continue;

                    if (heading.Type == V8Header.OldType)
                    {
                        v9.SetType(component, V8Header.NewType);
                        run.Report(
                            Changed(
                                "layouts.headingType",
                                $"Changed the type of '{heading.Id}' in {page.Path} from {V8Header.OldType} to {V8Header.NewType}.",
                                page,
                                component,
                                heading
                            )
                        );
                    }

                    if (heading.Size is null)
                    {
                        v9.SetSize(component, V8Header.DefaultSize);
                        run.Report(
                            Changed(
                                "layouts.headingSize",
                                $"Gave the heading '{heading.Id}' in {page.Path} the size {V8Header.DefaultSize}, which it has been shown at.",
                                page,
                                component,
                                heading
                            )
                        );
                    }
                }
            }
        });
    }

    private static Finding Changed(
        string code,
        string message,
        OpenFile<FormsLayoutDocument> page,
        LayoutComponentEntry component,
        V8Header heading
    ) => Finding.Changed(code, message, [new Evidence(page.Path, component.Range.Start.Line, heading.Id)]);
}
