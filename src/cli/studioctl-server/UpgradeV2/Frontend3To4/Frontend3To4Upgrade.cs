using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.UpgradeV2.Frontend3To4;

internal sealed class Frontend3To4Upgrade : IUpgrade
{
    public Task<Finding?> Preflight(string appFolder, CancellationToken token) => Task.FromResult<Finding?>(null);

    public Finding? Unsupported(AppDescription source) => null;

    public IReadOnlyList<IMigration> Migrations(AppDescription source) =>
        [
            new FrontendAssets(),
            new FormLayoutSet(),
            new CustomReceipt(),
            new MissingSettings(),
            new Footer(),
            new FrontendSchemas(),
            new TextDataSources(),
        ];

    public Finding? Verify(AppDescription before, AppDescription after)
    {
        if (after is not AppDescription.FormsApp { FrontendVersion.Major: 4 } app)
            return Finding.Failed(
                "frontend.version",
                "Index.cshtml must load frontend 4.",
                [new Evidence(AppPath.Parse(AppPaths.Index))]
            );
        if (app.LayoutSetsWithoutSettings.Count > 0)
            return Finding.Failed(
                "layouts.missingFolders",
                $"Missing UI folders with Settings.json for layout sets {string.Join(", ", app.LayoutSetsWithoutSettings)}.",
                [new Evidence(AppPath.Parse(AppPaths.LayoutSets))]
            );
        return null;
    }
}
