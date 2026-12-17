using Altinn.Studio.Cli.Upgrade.Forms;
using Altinn.Studio.Common.Domain.App;
using Microsoft.CodeAnalysis;

namespace Altinn.Studio.Cli.Upgrade.V7ToV8;

internal static class V7Code
{
    // v8 keeps most of Interface as obsolete types, but moves IProcessEngine out of it.
    public static readonly Derived<ProjectAnalysis> Analysis = new FormsProject(
        "v7",
        "Altinn.App.Core.Interface.IProcessEngine"
    ).Analysis();

    public static readonly CSharpFiles Files = new(FormsProject.Pattern, V7Code.Analysis);
    public static readonly CSharpFiles Program = Files.Only(AppPaths.Program);

    public static Evidence At(CSharpFile file, SyntaxNode node) => CSharpFile.At(file.Path, node, node.ToString());
}
