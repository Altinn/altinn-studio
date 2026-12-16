using Altinn.Studio.Cli.UpgradeV2.Forms;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.UpgradeV2.Frontend3To4;

internal sealed class Footer : IMigration
{
    public string Id => "frontend.footer";
    public string Name => "Accessibility link in the footer";

    public void Define(MigrationBuilder migration)
    {
        var footer = migration.Edits(FormsAppFiles.Footer);
        var ui = migration.Reads(FormsAppFiles.UiFiles);
        migration.Runs(run =>
        {
            if (run.Open(footer) is not { } file)
            {
                if (run.Read(ui).Count == 0)
                {
                    run.Report(Finding.Failed("checkout.missingUi", $"The app has no {AppPaths.Ui} folder."));
                    return;
                }
                var created = run.Create(footer, V8FooterWriter.Default);
                run.Report(
                    Finding.Changed(
                        "footer.created",
                        "Added the default footer with an accessibility link.",
                        [new Evidence(created.Path)]
                    )
                );
                return;
            }
            if (!V8FooterParser.TryParseLinks(file.Document, out var links, out var problem))
            {
                run.Report(
                    Finding.Warning(
                        "footer.invalid",
                        "Expected a footer array in footer.json. Kept the existing footer.",
                        [new Evidence(file.Path, problem.Range.Start.Line)]
                    )
                );
                return;
            }
            foreach (var link in links)
            {
                if (link.Target != "https://www.altinn.no/om-altinn/tilgjengelighet/")
                    continue;
                V8FooterWriter.SetTarget(file.Edit, link, "general.accessibility_url");
                run.Report(
                    Finding.Changed(
                        "footer.accessibility",
                        "Pointed the accessibility link at general.accessibility_url.",
                        [new Evidence(file.Path)]
                    )
                );
            }
        });
    }
}
