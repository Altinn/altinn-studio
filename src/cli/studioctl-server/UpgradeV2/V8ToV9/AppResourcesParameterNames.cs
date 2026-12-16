using Altinn.Studio.Cli.UpgradeV2.Forms;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Altinn.Studio.Cli.UpgradeV2.V8ToV9;

/// <summary>
/// Renames the argument in calls that name the model parameter of <c>IAppResources.GetModelJsonSchema</c>,
/// <c>GetXsdSchema</c> and <c>GetPrefillJson</c>. v9 calls that parameter <c>dataTypeId</c> on all three, so a call
/// that names it as v8 did does not compile. A call that passes the argument by position compiles as it is.
/// </summary>
internal sealed class AppResourcesParameterNames : IMigration
{
    private const string V9Name = "dataTypeId";

    private static readonly Dictionary<string, string> _v8Names = new(StringComparer.Ordinal)
    {
        ["GetModelJsonSchema"] = "modelId",
        ["GetXsdSchema"] = "modelId",
        ["GetPrefillJson"] = "dataModelName",
    };

    public string Id => "csharp.appResourcesParameterNames";
    public string Name => "IAppResources parameter names";
    public string CleanMessage => "No IAppResources calls pass the model parameter by its old name";

    public void Define(MigrationBuilder migration)
    {
        var code = migration.Edits(V8Code.Files);
        migration.Runs(run =>
        {
            foreach (var file in run.Open(code))
            {
                var resources = new ExpressionsOfType(file.Root, file.Semantics, "IAppResources");
                var named = Named(file.Root, resources).ToList();
                if (named.Count == 0)
                    continue;

                foreach (var (method, name) in named)
                    run.Report(Renamed(file, method, name));
                file.Replace(
                    file.Root.ReplaceNodes(
                        named.Select(found => found.Name),
                        (_, name) => name.WithName(SyntaxFactory.IdentifierName(V9Name).WithTriviaFrom(name.Name))
                    )
                );
            }
        });
    }

    // The arguments that name the parameter as v8 did, each with the method it is passed to.
    private static IEnumerable<(string Method, NameColonSyntax Name)> Named(
        CompilationUnitSyntax root,
        ExpressionsOfType resources
    )
    {
        foreach (var invocation in root.DescendantNodes().OfType<InvocationExpressionSyntax>())
        {
            if (
                AppLibrary.Call(invocation) is not var (receiver, method)
                || !_v8Names.TryGetValue(method.Identifier.Text, out var v8Name)
                || !resources.Has(receiver)
            )
                continue;

            foreach (var argument in invocation.ArgumentList.Arguments)
            {
                if (argument.NameColon is { } name && name.Name.Identifier.Text == v8Name)
                    yield return (method.Identifier.Text, name);
            }
        }
    }

    private static Finding Renamed(CSharpFile file, string method, NameColonSyntax name) =>
        Finding.Changed(
            "csharp.rewrite.renameDataTypeArguments",
            $"Renamed the argument {name.Name.Identifier.Text} of {method} to {V9Name} in {file.Path}, which is what v9 calls the parameter.",
            [new Evidence(file.Path, name.GetLocation().GetLineSpan().StartLinePosition.Line + 1, method)]
        );
}
