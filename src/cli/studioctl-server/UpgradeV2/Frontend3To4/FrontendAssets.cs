using Altinn.Studio.Cli.UpgradeV2.Forms;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.UpgradeV2.Frontend3To4;

internal sealed class FrontendAssets : IMigration
{
    public string Id => "frontend.assets";
    public string Name => "Frontend stylesheet and script";

    public void Define(MigrationBuilder migration)
    {
        var index = migration.Edits(FormsAppFiles.IndexPage);
        migration.Runs(run =>
        {
            if (run.Open(index) is not { } file)
            {
                run.Report(Finding.Failed("checkout.missingIndex", $"The app has no {AppPaths.Index}."));
                return;
            }
            var writer = new V8IndexWriter(file.Edit);
            foreach (var asset in Frontend3IndexParser.Assets(file.Document))
            {
                if (!writer.SetFrontend4Asset(asset))
                    continue;
                var message = asset.Kind switch
                {
                    IndexAssetKind.Stylesheet => "Set the stylesheet to frontend 4.",
                    IndexAssetKind.Script => "Set the script to frontend 4.",
                    _ => "Removed a separate font or icon line.",
                };
                run.Report(Finding.Changed("frontend.asset", message, [new Evidence(file.Path, asset.Line)]));
            }
        });
    }
}
