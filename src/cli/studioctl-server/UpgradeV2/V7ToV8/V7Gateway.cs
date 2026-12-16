using Altinn.Studio.Cli.UpgradeV2.Forms;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Altinn.Studio.Cli.UpgradeV2.V7ToV8;

internal sealed class V7Gateway : IMigration
{
    private const string Gateway = "Altinn.App.Core.Features.IProcessExclusiveGateway";
    private const string Models = "Altinn.App.Core.Models.Process";
    public string Id => "csharp.v7Gateway";
    public string Name => "Gateway information in FilterAsync";

    public void Define(MigrationBuilder migration)
    {
        var code = migration.Edits(V7Code.Files);
        migration.Runs(run =>
        {
            var files = run.Open(code);
            var names = CSharpNames.Of(files.Select(file => file.Root));
            foreach (var file in files)
            {
                var edits = new Dictionary<MethodDeclarationSyntax, MethodDeclarationSyntax>();
                bool import = false;
                foreach (var method in file.Root.DescendantNodes().OfType<MethodDeclarationSyntax>())
                {
                    if (
                        method.Identifier.ValueText != "FilterAsync"
                        || method.ParameterList.Parameters.Count != 2
                        || (file.Semantics is null && !HasGatewayParameters(method))
                        || !V7Feature.Implements(method, Gateway, file.Semantics, names)
                    )
                        continue;
                    var type = TypeName.Written(
                        Models + ".ProcessGatewayInformation",
                        method,
                        file.Semantics,
                        names,
                        [Models]
                    );
                    import |= type is IdentifierNameSyntax && !names.Imports(method, Models);
                    edits[method] = V7Feature.Append(method, type, "processGatewayInformation");
                    run.Report(
                        Finding.Changed(
                            "csharp.gatewayInformation",
                            $"Added the ProcessGatewayInformation parameter to FilterAsync in {file.Path}.",
                            [V7Code.At(file, method.ParameterList)]
                        )
                    );
                }
                if (edits.Count == 0)
                    continue;
                var root = file.Root.ReplaceNodes(edits.Keys, (before, _) => edits[before]);
                file.Replace(import ? V7Code.Import(root, Models) : root);
            }
        });
    }

    private static bool HasGatewayParameters(MethodDeclarationSyntax method)
    {
        var parameters = method.ParameterList.Parameters;
        var flows = parameters[0].Type;
        return (flows is QualifiedNameSyntax name ? name.Right : flows)
                is GenericNameSyntax { Identifier.ValueText: "List", TypeArgumentList.Arguments: [NameSyntax item] }
            && item.GetLastToken().ValueText == "SequenceFlow"
            && parameters[1].Type?.GetLastToken().ValueText == "Instance";
    }
}
