using System.Text.Json.Serialization;
using Altinn.App.Analyzers;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Altinn.App.SourceGenerator.Tests.SourceReaderTests;

public class InheritedPropertyTests
{
    [Fact]
    public void CreateRootSymbolNode_ListsOwnPropertiesBeforeInheritedOnes()
    {
        var source = """
            public class Grandparent
            {
                public string FromGrandparent { get; set; }
            }

            public class Parent : Grandparent
            {
                public string FromParent { get; set; }
            }

            public class TestClass : Parent
            {
                public string Own { get; set; }
            }
            """;

        Assert.Equal(["Own: string", "FromParent: string", "FromGrandparent: string"], DescribeProperties(source));
    }

    [Fact]
    public void CreateRootSymbolNode_AppliesTheSkipRulesToInheritedProperties()
    {
        var source = """
            using System.Text.Json.Serialization;

            public class Parent
            {
                public string Kept { get; set; }

                public string ReadOnly => Kept;

                [JsonIgnore]
                public string Ignored { get; set; }

                protected string Protected { get; set; }
            }

            public class TestClass : Parent { }
            """;

        Assert.Equal(["Kept: string"], DescribeProperties(source));
    }

    [Fact]
    public void CreateRootSymbolNode_SkipsPropertiesWithAnAccessorTheGeneratedCodeCannotCall()
    {
        var source = """
            public class Parent
            {
                public string Kept { get; set; }

                public string PrivateSet { get; private set; }

                public string ProtectedSet { get; protected set; }

                public string PrivateGet { private get; set; }

                public string PrivateInit { get; private init; }
            }

            public class TestClass : Parent
            {
                public string OwnPrivateSet { get; private set; }
            }
            """;

        Assert.Equal(["Kept: string"], DescribeProperties(source));
    }

    [Theory]
    [InlineData("public string Code { get; init; }", null, "an init accessor")]
    [InlineData("[JsonInclude] public string Code { get; private set; }", "global::Parent", "a non-public accessor")]
    public void CreateRootSymbolNode_MarksAPropertyWithFormDataTheGeneratedCodeCannotAssignAsNotSupported(
        string property,
        string? reflectionTypeName,
        string reason
    )
    {
        var source = $$"""
            using System.Text.Json.Serialization;

            public class Parent
            {
                {{property}}
            }

            public class TestClass : Parent { }
            """;

        var compilation = CreateCompilation("App", source);
        List<Diagnostic> diagnostics = [];
        var rootNode = FormDataWrapperUtils.CreateRootSymbolNode("TestClass", compilation, diagnostics);

        var node = Assert.Single(rootNode?.Properties ?? []);
        Assert.True(node.IsNotSupported);
        Assert.Equal("string", node.TypeName);
        Assert.Equal(reflectionTypeName, node.ReflectionTypeName);
        Assert.StartsWith(
            "Parent.Code is not supported by the generated form data wrapper (ALTINNAPP0003)",
            node.NotSupportedMessage
        );
        Assert.Contains(reason, node.NotSupportedMessage);
        Assert.Equal("ALTINNAPP0003", Assert.Single(diagnostics).Id);
    }

    [Fact]
    public void CreateRootSymbolNode_ListsRedeclaredAndOverriddenPropertiesOnce()
    {
        var source = """
            using System.Text.Json.Serialization;

            public class Parent
            {
                [JsonPropertyName("redeclaredInParent")]
                public string Redeclared { get; set; }

                [JsonPropertyName("overriddenInParent")]
                public virtual string Overridden { get; set; }

                public string Inherited { get; set; }
            }

            public class TestClass : Parent
            {
                [JsonPropertyName("redeclared")]
                public new int Redeclared { get; set; }

                [JsonPropertyName("overridden")]
                public override string Overridden { get; set; }
            }
            """;

        Assert.Equivalent(
            new[] { "redeclared: int", "overridden: string", "Inherited: string" },
            DescribeProperties(source),
            strict: true
        );
    }

    [Fact]
    public void CreateRootSymbolNode_LeavesOutPropertiesHiddenByAnotherKindOfMember()
    {
        var source = """
            public class Parent
            {
                public string HiddenByField { get; set; }

                public string HiddenByMethod { get; set; }

                public string Inherited { get; set; }
            }

            public class TestClass : Parent
            {
                public new int HiddenByField;

                public new int HiddenByMethod() => 0;
            }
            """;

        Assert.Equal(["Inherited: string"], DescribeProperties(source));
    }

    [Fact]
    public void CreateRootSymbolNode_KeepsPropertiesBehindMembersTheGeneratedCodeCannotAccess()
    {
        var source = """
            public class Parent
            {
                public string BehindPrivateProperty { get; set; }

                public string BehindPrivateField { get; set; }
            }

            public class TestClass : Parent
            {
                private new int BehindPrivateProperty { get; set; }

                private new int BehindPrivateField;
            }
            """;

        Assert.Equal(["BehindPrivateProperty: string", "BehindPrivateField: string"], DescribeProperties(source));
    }

    [Fact]
    public void CreateRootSymbolNode_ReadsGenericBaseClassPropertiesWithTheTypeArguments()
    {
        var source = """
            using System.Collections.Generic;

            public class Item { }

            public class Parent<T>
            {
                public List<T> Items { get; set; }
            }

            public class TestClass : Parent<Item> { }
            """;

        Assert.Equal(["Items: global::System.Collections.Generic.List<global::Item>"], DescribeProperties(source));
    }

    [Fact]
    public void CreateRootSymbolNode_StopsAtBaseClassesInSystem()
    {
        var source = """
            using System.Collections.Generic;

            public class Parent : List<string>
            {
                public string FromParent { get; set; }
            }

            public class TestClass : Parent { }
            """;

        Assert.Equal(["FromParent: string"], DescribeProperties(source));
    }

    [Fact]
    public void CreateRootSymbolNode_SkipsInternalPropertiesOfAnotherAssembly()
    {
        var library = CreateCompilation(
            "Library",
            """
            public class Parent
            {
                public string Public { get; set; }

                internal string InternalToLibrary { get; set; }
            }
            """
        );
        var source = """
            public class TestClass : Parent
            {
                internal string InternalToApp { get; set; }
            }
            """;

        Assert.Equivalent(
            new[] { "InternalToApp: string", "Public: string" },
            DescribeProperties(source, library.ToMetadataReference()),
            strict: true
        );
    }

    private static string[] DescribeProperties(string source, params MetadataReference[] references)
    {
        var compilation = CreateCompilation("App", source, references);
        var rootNode = FormDataWrapperUtils.CreateRootSymbolNode("TestClass", compilation, []);

        Assert.NotNull(rootNode);
        return rootNode
            .Properties.Select(property => $"{property.JsonName}: {property.ListType ?? property.TypeName}")
            .ToArray();
    }

    private static CSharpCompilation CreateCompilation(
        string assemblyName,
        string source,
        params MetadataReference[] references
    )
    {
        var platformReferences = AppDomain
            .CurrentDomain.GetAssemblies()
            .Where(assembly => !assembly.IsDynamic && !string.IsNullOrWhiteSpace(assembly.Location))
            .Select(assembly => MetadataReference.CreateFromFile(assembly.Location))
            .Append(MetadataReference.CreateFromFile(typeof(JsonIgnoreAttribute).Assembly.Location));

        return CSharpCompilation.Create(
            assemblyName,
            [CSharpSyntaxTree.ParseText(source)],
            [.. platformReferences, .. references],
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary)
        );
    }
}
