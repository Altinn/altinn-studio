using Altinn.Studio.Cli.Upgrade;
using Altinn.Studio.Cli.Upgrade.v8Tov9;

namespace Studioctl.Tests.Upgrade.v8Tov9;

internal static class LayoutTestExtensions
{
    public static async Task<T> ApplyLayouts<T>(this TempAppFolder app, Func<LayoutMigrationWorkspace, T> transform)
    {
        var token = TestContext.Current.CancellationToken;
        var workspace = await LayoutMigrationWorkspace.Load(app.App, token);
        Assert.NotNull(workspace);
        var result = transform(workspace);
        UpgradeWorkspace.ApplyDirect(app.Root, workspace.PlanEdits(token));
        return result;
    }
}
