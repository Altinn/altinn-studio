using Altinn.Studio.Cli.UpgradeV2.V8ToV9;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Studioctl.Tests.UpgradeV2;

/// <summary>
/// A type that a migration adds to code is written by its name alone where that name means it once the upgrade has
/// run, and from <c>global::</c> where something else has the name.
/// </summary>
public sealed class TypeNamesTests
{
    private const string Token = "System.Threading.CancellationToken";

    // How the type is written in the first method of the first file, with or without the compiler.
    private static string Written(string fullName, bool compiled, params string[] files)
    {
        CompilationUnitSyntax[] roots =
        [
            .. files.Select(code =>
                CSharpSyntaxTree
                    .ParseText(code, cancellationToken: TestContext.Current.CancellationToken)
                    .GetCompilationUnitRoot(TestContext.Current.CancellationToken)
            ),
        ];
        var at = roots[0].DescendantNodes().OfType<MethodDeclarationSyntax>().First();
        var semantics = compiled
            ? TestProject
                .Referencing()
                .WithoutCode.AddSyntaxTrees(roots.Select(root => root.SyntaxTree))
                .GetSemanticModel(roots[0].SyntaxTree)
            : null;
        return TypeNames.Written(fullName, at, semantics, CSharpNames.Of(roots)).ToString();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ANamespaceTheUpgradeBringsNeedsNoImportInTheFile(bool compiled)
    {
        Assert.Equal("CancellationToken", Written(Token, compiled, "class A { void M() { } }"));
        Assert.Equal(
            "IInstanceDataAccessor",
            Written("Altinn.App.Core.Features.IInstanceDataAccessor", compiled, "class A { void M() { } }")
        );
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AnotherNamespaceNeedsTheFileToImportIt(bool compiled)
    {
        const string type = "System.Text.StringBuilder";

        Assert.Equal("StringBuilder", Written(type, compiled, "using System.Text; class A { void M() { } }"));
        Assert.Equal("global::" + type, Written(type, compiled, "class A { void M() { } }"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ANameTheAppHasForATypeOfItsOwnIsWrittenInFull(bool compiled)
    {
        Assert.Equal(
            "global::" + Token,
            Written(Token, compiled, "class A { void M() { } }", "namespace Mine; class CancellationToken { }")
        );
    }

    [Fact]
    public void WithTheProjectANameThatMeansAnotherTypeWhereItIsWrittenIsWrittenInFull()
    {
        Assert.Equal(
            "global::" + Token,
            Written(Token, compiled: true, "using CancellationToken = System.Int32; class A { void M() { } }")
        );
    }
}
