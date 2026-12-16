using Altinn.Studio.Cli.Upgrade.Forms;

namespace Altinn.Studio.Cli.Upgrade.V8ToV9;

internal static class V8Project
{
    private static readonly FormsProject _project = new("v8", "Altinn.App.Core.Features.IProcessTaskEnd");

    public static readonly Derived<CSharpProject> Value = _project.Analysis();

    internal static string? Problem(LoadedCSharpProject loaded, CancellationToken token) =>
        _project.Problem(loaded, token);
}
