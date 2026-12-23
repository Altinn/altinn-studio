using Altinn.App.Analyzers;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Altinn.App.SourceGenerator.Tests.SourceReaderTests;

public class RecursiveTypeTests
{
    [Theory]
    [InlineData(
        "public class TestClass { public TestClass Next { get; set; } }",
        "TestClass.Next",
        "global::TestClass"
    )]
    [InlineData(
        "public class TestClass { public System.Collections.Generic.List<TestClass> Next { get; set; } }",
        "TestClass.Next",
        "global::TestClass"
    )]
    [InlineData(
        "public class Parent { public TestClass Child { get; set; } } public class TestClass : Parent { }",
        "Parent.Child",
        "global::TestClass"
    )]
    // The type argument grows on each level, so the type never repeats
    [InlineData(
        "public class Parent<T> { public Child<Child<T>> Next { get; set; } } public class Child<T> : Parent<T> { }"
            + " public class TestClass : Parent<int> { }",
        "Parent<Child<int>>.Next",
        "global::Child<T>"
    )]
    [InlineData(
        "public class Node<T> { public Node<System.Collections.Generic.List<T>> Next { get; set; } }"
            + " public class TestClass { public Node<int> Node { get; set; } }",
        "Node<int>.Next",
        "global::Node<T>"
    )]
    public void CreateRootSymbolNode_MarksThePropertyWhereATypeContainsItselfAsNotSupported(
        string source,
        string property,
        string type
    )
    {
        var rootNode = CreateRootSymbolNode(source, out var diagnostics);

        var node = Assert.Single(rootNode?.Properties ?? []);
        while (!node.IsNotSupported)
        {
            node = Assert.Single(node.Properties);
        }
        Assert.StartsWith($"{property} is not supported", node.NotSupportedMessage);
        Assert.EndsWith($"Types that contain themselves are not supported. Type: {type}", node.NotSupportedMessage);
        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal("ALTINNAPP0003", diagnostic.Id);
        Assert.True(diagnostic.Location.IsInSource);
    }

    [Fact]
    public void CreateRootSymbolNode_MarksEachPropertyWhereATypeBranchesIntoItselfAsNotSupported()
    {
        // Read to the depth limit, each level would have two new types, and the tree 2^64 nodes
        var source = """
            public class Wrapper<T> { }

            public class Node<T>
            {
                public Node<Wrapper<T>> First { get; set; }

                public Node<Wrapper<Wrapper<T>>> Second { get; set; }

                public string Value { get; set; }
            }

            public class TestClass : Node<int> { }
            """;

        var rootNode = CreateRootSymbolNode(source, out var diagnostics);

        Assert.NotNull(rootNode);
        Assert.Equal(
            ["First", "Second"],
            diagnostics.Select(d => d.Location.SourceTree!.GetText().ToString(d.Location.SourceSpan))
        );
    }

    [Fact]
    public void CreateRootSymbolNode_MarksThePropertyAtTheDepthLimitAsNotSupported()
    {
        // TestClass is the first of 70 nested classes, and the 64th has the property where reading stops
        var classes = Enumerable
            .Range(1, 69)
            .Select(i => $"public class Level{i} {{ public Level{i + 1} Next {{ get; set; }} }}")
            .Append("public class Level70 { public string Value { get; set; } }")
            .Append("public class TestClass { public Level1 Next { get; set; } }");

        var rootNode = CreateRootSymbolNode(string.Join("\n", classes), out var diagnostics);

        var depth = 1;
        var node = Assert.Single(rootNode?.Properties ?? []);
        while (!node.IsNotSupported)
        {
            depth++;
            node = Assert.Single(node.Properties);
        }
        Assert.Equal(64, depth);
        Assert.StartsWith("Level63.Next is not supported", node.NotSupportedMessage);
        Assert.EndsWith(
            "Types nested more than 64 levels deep are not supported. Type: global::Level64",
            node.NotSupportedMessage
        );
        Assert.Single(diagnostics);
    }

    [Fact]
    public void CreateRootSymbolNode_ReadsTypesNestedAsDeepAsSystemTextJsonReads()
    {
        // TestClass is the first of the 64 levels that JsonSerializerOptions.MaxDepth allows by default
        var wrappers = string.Concat(Enumerable.Repeat("Wrapper<", 63)) + "string" + new string('>', 63);
        var source = $$"""
            public class Wrapper<T>
            {
                public T Value { get; set; }
            }

            public class TestClass
            {
                public {{wrappers}} Value { get; set; }
            }
            """;

        var rootNode = CreateRootSymbolNode(source, out var diagnostics);

        Assert.NotNull(rootNode);
        Assert.Empty(diagnostics);
    }

    private static ModelPathNode? CreateRootSymbolNode(string source, out List<Diagnostic> diagnostics)
    {
        var compilation = CSharpCompilation.Create(
            "App",
            [CSharpSyntaxTree.ParseText(source)],
            [MetadataReference.CreateFromFile(typeof(object).Assembly.Location)],
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary)
        );

        diagnostics = [];
        return FormDataWrapperUtils.CreateRootSymbolNode("TestClass", compilation, diagnostics);
    }
}
