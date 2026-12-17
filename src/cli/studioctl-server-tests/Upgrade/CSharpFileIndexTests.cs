using Altinn.Studio.Cli.Upgrade;
using Altinn.Studio.Cli.Upgrade.Forms;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Studioctl.Tests.Upgrade;

public sealed class CSharpFileIndexTests
{
    private static SyntaxNode Parse(string code) =>
        CSharpSyntaxTree
            .ParseText(code, CSharpDocument.WithoutProject, cancellationToken: TestContext.Current.CancellationToken)
            .GetRoot(TestContext.Current.CancellationToken);

    [Fact]
    public void OfCachesIndexPerSyntaxNodeRoot()
    {
        var root = Parse("public sealed class Sample { }");

        var first = CSharpFileIndex.Of(root);
        var second = CSharpFileIndex.Of(root);

        Assert.Same(first, second);
    }

    [Fact]
    public void IdentifiersMatchPlainVerbatimAndUnicodeEscapedTokens()
    {
        var index = CSharpFileIndex.Of(
            Parse(
                """
                public sealed class F\u006fo
                {
                    public int @class { get; }
                }
                """
            )
        );

        Assert.True(index.HasIdentifier("Foo"));
        Assert.True(index.HasIdentifier("class"));
        Assert.False(index.HasIdentifier("@class"));
        Assert.False(index.HasIdentifier("Bar"));

        Assert.False(index.HasAnyIdentifier(new HashSet<string>(StringComparer.Ordinal)));
        Assert.True(index.HasAnyIdentifier(new HashSet<string>(StringComparer.Ordinal) { "Bar", "Foo" }));
        Assert.True(
            index.HasAnyIdentifier(
                new HashSet<string>(StringComparer.Ordinal) { "A", "B", "C", "D", "E", "F", "G", "class" }
            )
        );
        Assert.False(
            index.HasAnyIdentifier(
                new HashSet<string>(StringComparer.Ordinal) { "A", "B", "C", "D", "E", "F", "G", "H" }
            )
        );
        Assert.True(index.HasAnyIdentifier(["Bar", "Foo"]));
        Assert.False(index.HasAnyIdentifier(["Bar", "Baz"]));

        var empty = CSharpFileIndex.Of(Parse(""));
        Assert.False(empty.HasIdentifier("Foo"));
        Assert.False(empty.HasAnyIdentifier(["Foo"]));
        Assert.False(empty.HasAnyIdentifier(new HashSet<string>(StringComparer.Ordinal) { "Foo" }));
    }

    [Fact]
    public void HasNamespaceTokensRequiresEveryDottedSegment()
    {
        var index = CSharpFileIndex.Of(Parse("using Altinn.App.Core.Features;"));

        Assert.True(index.HasNamespaceTokens("Altinn.App.Core.Features"));
        Assert.True(index.HasNamespaceTokens("Altinn.App.Core"));
        Assert.True(index.HasNamespaceTokens("Features"));
        Assert.False(index.HasNamespaceTokens("Altinn.App.Core.Missing"));
        Assert.False(index.HasNamespaceTokens("Altinn.Missing.Core.Features"));
        Assert.False(index.HasNamespaceTokens("Missing.App.Core.Features"));
        Assert.False(index.HasNamespaceTokens(""));
    }

    [Theory]
    [InlineData("using Alias = System.String;", true)]
    [InlineData("global using Alias = System.String;", true)]
    [InlineData("namespace Demo;\nusing Alias = System.String;", true)]
    [InlineData("namespace Outer { namespace Inner { using Alias = System.String; } }", true)]
    [InlineData("using System;\nusing static System.Math;\nnamespace Demo { public class C { } }", false)]
    public void HasUsingAliasFindsAliasesAtEveryNamespaceScope(string code, bool expected)
    {
        var index = CSharpFileIndex.Of(Parse(code));

        Assert.Equal(expected, index.HasUsingAlias);
    }

    [Theory]
    [InlineData("class C { object x = new(); }", true)]
    [InlineData("class C { string s = new('a', 3); }", true)]
    [InlineData("class C { object x = new object(); }", false)]
    [InlineData("class C { int[] a = new int[1]; }", false)]
    [InlineData("class C { int[] a = new[] { 1 }; }", false)]
    [InlineData("class C { object a = new { X = 1 }; }", false)]
    [InlineData("class Base { public void M() { } }\nclass Sub : Base { public new void M() { } }", false)]
    public void HasImplicitObjectCreationMatchesOnlyTargetTypedNew(string code, bool expected)
    {
        var index = CSharpFileIndex.Of(Parse(code));

        Assert.Equal(expected, index.HasImplicitObjectCreation);
    }

    [Fact]
    public void DisabledTextDecodesValidUnicodeEscapesAndPreservesInvalidCodePoints()
    {
        var plain = CSharpFileIndex.Of(Parse("class C { }"));
        Assert.False(plain.HasDisabledText);
        Assert.Empty(plain.UnescapedDisabledTexts);

        var enabledOnly = CSharpFileIndex.Of(
            Parse(
                """
                #if true
                class C { }
                #endif
                """
            )
        );
        Assert.False(enabledOnly.HasDisabledText);
        Assert.Empty(enabledOnly.UnescapedDisabledTexts);

        var disabled = CSharpFileIndex.Of(
            Parse(
                """
                #if false
                D\u0061taClient \U00000049DataClient \uD800 \UFFFFFFFF;
                #endif
                """
            )
        );
        Assert.True(disabled.HasDisabledText);
        var text = Assert.Single(disabled.UnescapedDisabledTexts);
        Assert.Contains(@"DataClient IDataClient \uD800 \UFFFFFFFF;", text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("/// <summary>See <see cref=\"System.String\"/>.</summary>\nclass C { }", true)]
    [InlineData("/** <summary>See <seealso cref=\"System.String\"/>.</summary> */\nclass C { }", true)]
    [InlineData("/// <summary>Plain documentation without cref.</summary>\nclass C { }", false)]
    [InlineData("// <see cref=\"System.String\"/>\nclass C { }", false)]
    [InlineData("class C { }", false)]
    public void HasXmlCrefDetectsOnlyXmlDocumentationCrefAttributes(string code, bool expected)
    {
        var index = CSharpFileIndex.Of(Parse(code));

        Assert.Equal(expected, index.HasXmlCref);
    }
}
