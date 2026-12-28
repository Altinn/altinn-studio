using Altinn.Studio.Cli.Upgrade.Forms;
using Altinn.Studio.Cli.Upgrade.V8ToV9;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Studioctl.Tests.Upgrade;

/// <summary>
/// A type that a migration adds to code is written by its name alone, with a using directive for its namespace where
/// the file needs one, where the compiler confirms the name or, without the project, where the file already writes
/// the name alone for the type. Otherwise it is written with its namespace in front, and from <c>global::</c> only
/// where the first part of the namespace means something else.
/// </summary>
public sealed class TypeNamesTests
{
    private const string Token = "System.Threading.CancellationToken";

    // How the type is written in the first method of the first file, with or without the compiler.
    private static string Written(string fullName, bool compiled, params string[] files) =>
        WrittenWithImport(fullName, compiled, files).Name.ToString();

    private static WrittenType WrittenWithImport(string fullName, bool compiled, params string[] files)
    {
        var roots = Roots(files);
        var at = roots[0].DescendantNodes().OfType<MethodDeclarationSyntax>().First();
        var semantics = compiled
            ? TestProject
                .Referencing()
                .WithoutCode.AddSyntaxTrees(roots.Select(root => root.SyntaxTree))
                .GetSemanticModel(roots[0].SyntaxTree)
            : null;
        return TypeNames.Written(fullName, at, semantics, CSharpNames.Of(roots));
    }

    // How a type of the new library is written in the first method of the first file.
    private static WrittenType OfTheNewLibrary(string fullName, params string[] files)
    {
        var roots = Roots(files);
        var at = roots[0].DescendantNodes().OfType<MethodDeclarationSyntax>().First();
        return TypeNames.OfTheNewLibrary(fullName, at, CSharpNames.Of(roots));
    }

    private static CompilationUnitSyntax[] Roots(string[] files) =>
        [
            .. files.Select(code =>
                CSharpSyntaxTree
                    .ParseText(code, cancellationToken: TestContext.Current.CancellationToken)
                    .GetCompilationUnitRoot(TestContext.Current.CancellationToken)
            ),
        ];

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

        Assert.Equal((compiled ? "CancellationToken" : Token, null), (token.Name.ToString(), token.Import));
        Assert.Equal(
            (compiled ? "IInstanceDataAccessor" : "Altinn.App.Core.Features.IInstanceDataAccessor", null),
            (accessor.Name.ToString(), accessor.Import)
        );
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AnotherNamespaceIsImportedOnlyWithTheProject(bool compiled)
    {
        const string type = "System.Text.StringBuilder";

        var imported = WrittenWithImport(type, compiled, "using System.Text; class A { void M() { } }");
        var notImported = WrittenWithImport(type, compiled, "class A { void M() { } }");

        Assert.Equal((compiled ? "StringBuilder" : type, null), (imported.Name.ToString(), imported.Import));
        Assert.Equal(
            compiled ? ("StringBuilder", "System.Text") : (type, null),
            (notImported.Name.ToString(), notImported.Import)
        );
    }

    [Fact]
    public void WithoutTheProjectANameTheFileWritesAloneForTheTypeIsWrittenAlone()
    {
        var type = WrittenWithImport(
            "System.Text.StringBuilder",
            compiled: false,
            "using System.Text; class A { StringBuilder b; void M() { } }"
        );
        var attribute = WrittenWithImport(
            "System.Xml.Serialization.XmlAttributeAttribute",
            compiled: false,
            "using System.Xml.Serialization; class A { [XmlAttribute(\"a\")] public string X { get; set; } void M() { } }"
        );

        Assert.Equal(("StringBuilder", null), (type.Name.ToString(), type.Import));
        Assert.Equal(("XmlAttributeAttribute", null), (attribute.Name.ToString(), attribute.Import));
    }

    [Fact]
    public void WithoutTheProjectANameAnotherImportedNamespaceAlsoHasIsWrittenInFull()
    {
        var ignore = WrittenWithImport(
            "System.Text.Json.Serialization.JsonIgnoreAttribute",
            compiled: false,
            """
            using Newtonsoft.Json;
            using System.Text.Json.Serialization;
            public class Row
            {
                [JsonProperty("id")]
                [JsonPropertyName("id")]
                public string Id { get; set; }
                public bool ShouldSerializeId() => true;
            }
            """
        );

        Assert.Equal(
            ("System.Text.Json.Serialization.JsonIgnoreAttribute", null),
            (ignore.Name.ToString(), ignore.Import)
        );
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

        Assert.Equal((type, null), (ambiguous.Name.ToString(), ambiguous.Import));
        Assert.Equal(("StringBuilder", "System.Text"), (enclosed.Name.ToString(), enclosed.Import));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ANameTheAppHasForATypeOfItsOwnIsWrittenInFull(bool compiled)
    {
        Assert.Equal(
            Token,
            Written(Token, compiled, "class A { void M() { } }", "namespace Mine; class CancellationToken { }")
        );
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ANamespaceWhoseFirstPartTheAppHasForATypeIsWrittenFromGlobal(bool compiled)
    {
        Assert.Equal(
            "global::" + Token,
            Written(
                Token,
                compiled,
                "class A { void M() { } }",
                "namespace Mine; class System { } class CancellationToken { }"
            )
        );
    }

    [Fact]
    public void WithTheProjectANameThatMeansAnotherTypeWhereItIsWrittenIsWrittenInFull()
    {
        Assert.Equal(
            Token,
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
            "System.Guid",
            TypeNames.Written("System.Guid", at, semantics, CSharpNames.Of([root])).Name.ToString()
        );
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AUsingAliasToAnotherTypeIsWrittenInFull(bool compiled)
    {
        Assert.Equal(
            Token,
            Written(
                Token,
                compiled,
                "using CancellationToken = System.Threading.CancellationTokenSource; class A { void M() { } }"
            )
        );
        Assert.Equal(
            Token,
            Written(
                Token,
                compiled,
                "class A { void M() { } }",
                "global using CancellationToken = System.Threading.CancellationTokenSource;"
            )
        );
    }

    [Fact]
    public void ATypeOfTheNewLibraryIsWrittenByItsNameUnlessTheAppHasTheName()
    {
        const string type = "System.Text.StringBuilder";

        var free = OfTheNewLibrary(type, "class A { void M() { } }");
        var declared = OfTheNewLibrary(type, "class A { void M() { } }", "namespace Mine; class StringBuilder { }");

        Assert.Equal(("StringBuilder", "System.Text"), (free.Name.ToString(), free.Import));
        Assert.Equal((type, null), (declared.Name.ToString(), declared.Import));
    }
}
