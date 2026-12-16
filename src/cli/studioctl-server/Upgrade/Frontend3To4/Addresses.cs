using Altinn.Studio.Cli.Upgrade.Forms;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.Upgrade.Frontend3To4;

internal sealed class Addresses : IMigration
{
    public string Id => "layouts.addresses";
    public string Name => "Address components";

    public void Define(MigrationBuilder migration)
    {
        var pages = migration.Edits(FormsAppFiles.LayoutSetPages);
        var folders = migration.Reads(FormsAppFiles.UiFolderFiles);
        migration.Runs(run =>
        {
            foreach (var folder in UiFolders.Group(run.Read(folders)))
                if (UiFolders.Layouts(folder).Length == 0)
                    run.Report(UiFolders.MissingLayouts(folder.Key));
            foreach (var page in run.Open(pages))
            {
                var parser = new Frontend3LayoutParser(page.Document);
                var v4 = new V8LayoutWriter(page.Edit);
                // Report unreadable components once, before any layout migration can remove them.
                foreach (var problem in parser.Problems)
                {
                    var reason = problem.Kind switch
                    {
                        AppFileProblemKind.Missing => "is missing",
                        AppFileProblemKind.Repeated => "is duplicated",
                        _ => "has the wrong type",
                    };
                    run.Report(
                        Finding.Warning(
                            "layouts.invalidComponent",
                            $"Skipped part of {page.Path} because {problem.Path} {reason}.",
                            [new Evidence(page.Path, problem.Range.Start.Line, problem.Path)]
                        )
                    );
                }
                foreach (var component in parser.Components)
                {
                    var entry = component.Entry;
                    if (component.Type != "AddressComponent")
                        continue;
                    v4.SetType(entry, "Address");
                    run.Report(
                        Finding.Changed(
                            Id,
                            $"Renamed AddressComponent '{component.Id}' to Address.",
                            [new Evidence(page.Path, entry.Range.Start.Line, component.Id)]
                        )
                    );
                }
            }
        });
    }
}
