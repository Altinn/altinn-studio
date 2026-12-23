using Altinn.App.Analyzers;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Altinn.App.SourceGenerator.Tests.SourceReaderTests;

public class CollectionTypeTests
{
    [Theory]
    [InlineData("ListValue", true)]
    [InlineData("CustomListValue", true)]
    [InlineData("HashSetValue", false)]
    [InlineData("CustomHashSetValue", false)]
    public void CreateRootSymbolNode_DetectsIndexableCollections(string propertyName, bool expectedIndexable)
    {
        var source = """
            using System.Collections.Generic;

            public class CustomList<T> : List<T>;

            public class CustomHashSet<T> : HashSet<T>;

            public class TestClass
            {
                public List<string>? ListValue { get; set; }
                public CustomList<string>? CustomListValue { get; set; }
                public HashSet<string>? HashSetValue { get; set; }
                public CustomHashSet<string>? CustomHashSetValue { get; set; }
            }
            """;

        var compilation = CreateCompilation(source);
        var rootNode = FormDataWrapperUtils.CreateRootSymbolNode("TestClass", compilation, []);

        var property = Assert.Single(rootNode?.Properties ?? [], p => p.CSharpName == propertyName);

        Assert.NotNull(property.ListType);
        Assert.Equal(expectedIndexable, property.IsIndexableList);
    }

    [Fact]
    public void CreateRootSymbolNode_ReadsAByteArrayAsAValue()
    {
        var source = """
            public class TestClass
            {
                public byte[]? Bytes { get; set; }
            }
            """;

        var compilation = CreateCompilation(source);
        var rootNode = FormDataWrapperUtils.CreateRootSymbolNode("TestClass", compilation, []);

        var property = Assert.Single(rootNode?.Properties ?? []);
        Assert.Null(property.ListType);
        Assert.True(property.IsJsonValueType);
        Assert.Equal("byte[]", property.TypeName);
    }

    [Theory]
    [InlineData("string[]", "string[]", "string", false)]
    [InlineData("string[]?", "string[]", "string", false)]
    [InlineData("string?[]", "string?[]", "string", true)]
    [InlineData("int[]", "int[]", "int", false)]
    [InlineData("int?[]", "int?[]", "int", true)]
    [InlineData("Item[]", "global::Item[]", "global::Item", false)]
    public void CreateRootSymbolNode_ReadsAnArrayAsAList(
        string type,
        string listType,
        string itemType,
        bool isItemNullable
    )
    {
        var source = $$"""
            #nullable enable
            public class Item
            {
                public string? Name { get; set; }
            }

            public class TestClass
            {
                public {{type}} Values { get; set; }
            }
            """;

        var compilation = CreateCompilation(source);
        var rootNode = FormDataWrapperUtils.CreateRootSymbolNode("TestClass", compilation, []);

        var property = Assert.Single(rootNode?.Properties ?? []);
        Assert.True(property.IsArray);
        Assert.True(property.IsIndexableList);
        Assert.Equal(listType, property.ListType);
        Assert.Equal(type.EndsWith('?'), property.IsNullableList);
        Assert.Equal(itemType, property.TypeName);
        Assert.Equal(isItemNullable, property.IsNullable);
    }

    [Theory]
    [InlineData("string[][]")]
    [InlineData("byte[][]")]
    [InlineData("byte[,]")]
    [InlineData("string[,]")]
    [InlineData("System.Collections.Generic.List<int[]>")]
    [InlineData("System.Collections.Generic.List<string[]?>")]
    [InlineData("System.Collections.Generic.List<int>[]")]
    [InlineData("System.Collections.Generic.List<System.Collections.Generic.List<int>>")]
    public void CreateRootSymbolNode_MarksNestedAndMultiDimensionalArraysAsNotSupported(string type)
    {
        var source = $$"""
            public class TestClass
            {
                public {{type}} Values { get; set; }
            }
            """;

        var compilation = CreateCompilation(source);

        List<Diagnostic> diagnostics = [];
        var rootNode = FormDataWrapperUtils.CreateRootSymbolNode("TestClass", compilation, diagnostics);

        var property = Assert.Single(rootNode?.Properties ?? []);
        Assert.True(property.IsNotSupported);
        Assert.Null(property.ListType);
        Assert.Contains("arrays or lists in an array or a list, are not supported", property.NotSupportedMessage);
        Assert.Equal("ALTINNAPP0003", Assert.Single(diagnostics).Id);
    }

    private static Compilation CreateCompilation(string source)
    {
        var syntaxTree = CSharpSyntaxTree.ParseText(source);

        var references = AppDomain
            .CurrentDomain.GetAssemblies()
            .Where(assembly => !assembly.IsDynamic && !string.IsNullOrWhiteSpace(assembly.Location))
            .Select(assembly => MetadataReference.CreateFromFile(assembly.Location));

        return CSharpCompilation.Create(
            "TestAssembly",
            [syntaxTree],
            references,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary)
        );
    }
}
