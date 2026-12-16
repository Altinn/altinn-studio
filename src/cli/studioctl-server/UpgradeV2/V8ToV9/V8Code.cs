using Altinn.Studio.Cli.UpgradeV2.Forms;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.UpgradeV2.V8ToV9;

/// <summary>
/// The C# files of the app that its project compiles, with what the names in them mean before the upgrade: as
/// <see cref="V8Project"/> compiled them.
/// </summary>
internal static class V8Code
{
    /// <summary>The code of the app, compiled as its project compiled it before the upgrade.</summary>
    public static readonly CSharpFiles Files = new(FormsProject.Pattern, compiledAs: V8Project.Value);

    /// <summary>The classes of the data models.</summary>
    public static readonly CSharpFiles DataModels = Files.Only(AppPaths.Models + "/**/*.cs");

    /// <summary>The file the app starts in, and registers its services in.</summary>
    public static readonly CSharpFiles Program = Files.Only(AppPaths.Program);
}
