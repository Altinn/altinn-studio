using Altinn.Studio.Cli.UpgradeV2.Forms;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.UpgradeV2.Frontend3To4;

internal sealed class TextDataSources : IMigration
{
    public string Id => "texts.dataSources";
    public string Name => "Data models in text variables";

    public void Define(MigrationBuilder migration)
    {
        var folder = migration.Reads(FormsAppFiles.TextFiles);
        var texts = migration.Reads(FormsAppFiles.FrontendTexts);
        migration.Runs(run =>
        {
            if (run.Read(folder).Count == 0)
                run.Report(Finding.Failed("checkout.missingTexts", $"The app has no {AppPaths.Texts} folder."));
            foreach (var file in run.Read(texts))
            {
                if (!new FormsTextResourcesParser(file.Document).TryParseDataSources(out var sources, out var problem))
                    run.Report(
                        Finding.Warning(
                            "texts.missingResources",
                            $"Could not check {file.Path}. Expected a resources array.",
                            [new Evidence(file.Path, problem.Range.Start.Line)]
                        )
                    );
                else if (sources.Contains("dataModel.default"))
                    run.Report(
                        Finding.Warning(
                            "texts.defaultModel",
                            $"Found dataModel.default in {file.Path}. Consider naming a specific data model for frontend 4.",
                            [new Evidence(file.Path)]
                        )
                    );
            }
        });
    }
}
