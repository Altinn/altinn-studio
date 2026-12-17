using Altinn.Studio.Cli.Upgrade.Forms;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.Upgrade.V8ToV9;

/// <summary>Where v9 validates a layout, a property left null can prevent the component from being shown.</summary>
internal sealed class NullLayoutProperties : IMigration
{
    public string Id => "layouts.nullProperties";
    public string Name => "Null component properties";
    public string CleanMessage => "No component properties need null values removed";

    public void Define(MigrationBuilder migration)
    {
        var pages = migration.Edits(FormsAppFiles.Layouts);
        migration.Runs(run =>
        {
            foreach (var page in run.Open(pages))
            {
                var parser = new V8LayoutParser(page.Document);
                var writer = new V9LayoutWriter(page.Edit);
                foreach (var entry in page.Document.Components)
                {
                    if (!parser.TryParse(entry, out var component, out _))
                        continue;

                    var properties = parser.NullProperties(entry);
                    if (properties.Count == 0)
                        continue;

                    foreach (var property in properties)
                    {
                        if (property.ShowsComponent)
                            writer.ShowInOverride(property);
                        else
                            writer.Remove(property);
                    }
                    run.Report(
                        Finding.Changed(
                            "layouts.updated",
                            $"Updated {properties.Count} null {(properties.Count == 1 ? "property" : "properties")} on '{component.Id}' in {page.Path} so v9 shows the component as before.",
                            [new Evidence(page.Path, entry.Range.Start.Line, component.Id)]
                        )
                    );
                }
            }
        });
    }
}
