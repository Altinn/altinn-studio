using Altinn.Studio.Cli.UpgradeV2.Forms;

namespace Altinn.Studio.Cli.UpgradeV2.V8ToV9;

internal static class V8Project
{
    private static readonly FormsProject _project = new("v8", "Altinn.App.Core.Features.IProcessTaskEnd");

    public static readonly Derived<CSharpProject> Value = _project.Analysis();

    internal static string? Problem(LoadedCSharpProject loaded, CancellationToken token) =>
        _project.Problem(loaded, token);
}
