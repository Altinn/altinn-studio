using Altinn.Studio.StudioctlServer.Upgrades.Migrations.v8Tov9;

namespace Altinn.Studio.StudioctlServer.Upgrades.Tests.v8Tov9;

internal static class LayoutTestExtensions
{
    public static async Task<T> ApplyLayouts<T>(this TempAppFolder app, Func<LayoutMigrationWorkspace, T> transform)
    {
        var token = TestContext.Current.CancellationToken;
        var workspace = await LayoutMigrationWorkspace.Load(app.Root, token);
        Assert.NotNull(workspace);
        var result = transform(workspace);
        DocumentEdit.ApplyAll(workspace.PlanEdits(token));
        return result;
    }
}
