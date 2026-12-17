using Altinn.Studio.Cli.Upgrade.Forms;
using Altinn.Studio.Cli.Upgrade.V8ToV9;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Studioctl.Tests.Upgrade;

/// <summary>
/// A type that a migration adds to code is written by its name alone, with a using directive for its namespace where
/// the file needs one, and from <c>global::</c> only where something else has the name.
/// </summary>
public sealed class TypeNamesTests
{
    private const string Token = "System.Threading.CancellationToken";

    // How the type is written in the first method of the first file, with or without the compiler.
    private static string Written(string fullName, bool compiled, params string[] files) =>
        WrittenWithImport(fullName, compiled, files).Name.ToString();

    private static WrittenType WrittenWithImport(string fullName, bool compiled, params string[] files)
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
        return TypeNames.Written(fullName, at, semantics, CSharpNames.Of(roots));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ANamespaceTheUpgradeBringsNeedsNoImportInTheFile(bool compiled)
    {
        var token = WrittenWithImport(Token, compiled, "class A { void M() { } }");
        var accessor = WrittenWithImport(
            "Altinn.App.Core.Features.IInstanceDataAccessor",
            compiled,
            "class A { void M() { } }"
        );

        Assert.Equal(("CancellationToken", null), (token.Name.ToString(), token.Import));
        Assert.Equal(("IInstanceDataAccessor", null), (accessor.Name.ToString(), accessor.Import));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AnotherNamespaceIsImportedWhereTheFileDoesNotHaveIt(bool compiled)
    {
        const string type = "System.Text.StringBuilder";

        var imported = WrittenWithImport(type, compiled, "using System.Text; class A { void M() { } }");
        var notImported = WrittenWithImport(type, compiled, "class A { void M() { } }");

        Assert.Equal(("StringBuilder", null), (imported.Name.ToString(), imported.Import));
        Assert.Equal(("StringBuilder", "System.Text"), (notImported.Name.ToString(), notImported.Import));
    }

    [Fact]
    public void WithTheProjectANamespaceWhoseUsingMakesAnotherNameAmbiguousIsWrittenInFull()
    {
        const string type = "System.Text.StringBuilder";
        const string mine = "namespace Mine { class Encoding { } }";

        var ambiguous = WrittenWithImport(
            type,
            compiled: true,
            "using Mine; class A { Encoding e; void M() { } }",
            mine
        );
        var enclosed = WrittenWithImport(
            type,
            compiled: true,
            "namespace Mine { class A { Encoding e; void M() { } } }",
            mine
        );

        Assert.Equal(("global::" + type, null), (ambiguous.Name.ToString(), ambiguous.Import));
        Assert.Equal(("StringBuilder", "System.Text"), (enclosed.Name.ToString(), enclosed.Import));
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

    [Theory]
    [InlineData(true, "class A { string Guid => \"x\"; void M() { _ = 1; } }")]
    [InlineData(false, "class A { string Guid => \"x\"; void M() { _ = 1; } }")]
    [InlineData(true, "class A { private string Guid = \"x\"; void M() { _ = 1; } }")]
    [InlineData(false, "class A { private string Guid = \"x\"; void M() { _ = 1; } }")]
    [InlineData(true, "class A(string Guid) { void M() { _ = 1; } }")]
    [InlineData(false, "class A(string Guid) { void M() { _ = 1; } }")]
    [InlineData(true, "class A { void M(string Guid) { _ = 1; } }")]
    [InlineData(false, "class A { void M(string Guid) { _ = 1; } }")]
    [InlineData(true, "class A { void M() { var Guid = \"x\"; _ = 1; } }")]
    [InlineData(false, "class A { void M() { var Guid = \"x\"; _ = 1; } }")]
    public void ANameShadowedByAMemberLocalOrParameterInAnExpressionIsWrittenInFull(bool compiled, string code)
    {
        var tree = CSharpSyntaxTree.ParseText(code, cancellationToken: TestContext.Current.CancellationToken);
        var root = tree.GetCompilationUnitRoot(TestContext.Current.CancellationToken);
        var at = root.DescendantNodes().OfType<ExpressionStatementSyntax>().First();
        var semantics = compiled
            ? TestProject.Referencing().WithoutCode.AddSyntaxTrees(tree).GetSemanticModel(tree)
            : null;

        Assert.Equal(
            "global::System.Guid",
            TypeNames.Written("System.Guid", at, semantics, CSharpNames.Of([root])).Name.ToString()
        );
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AUsingAliasToAnotherTypeIsWrittenInFull(bool compiled)
    {
        Assert.Equal(
            "global::" + Token,
            Written(
                Token,
                compiled,
                "using CancellationToken = System.Threading.CancellationTokenSource; class A { void M() { } }"
            )
        );
        Assert.Equal(
            "global::" + Token,
            Written(
                Token,
                compiled,
                "class A { void M() { } }",
                "global using CancellationToken = System.Threading.CancellationTokenSource;"
            )
        );
    }
}
