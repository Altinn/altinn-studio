using Altinn.Studio.Cli.UpgradeV2.Forms;

namespace Altinn.Studio.Cli.UpgradeV2.V7ToV8;

internal static class V7Project
{
    // v8 keeps most of Interface as obsolete types, but moves IProcessEngine out of it.
    public static readonly Derived<CSharpProject> Value = new FormsProject(
        "v7",
        "Altinn.App.Core.Interface.IProcessEngine"
    ).Analysis();
}
