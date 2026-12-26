using System.Text.Json;
using Altinn.App.Analyzers.SourceTextGenerator;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Altinn.App.SourceGenerator.Tests.SourceReaderTests;

public class JsonNameTests
{
    [Theory]
    [InlineData("Navn")]
    [InlineData("navn")]
    [InlineData("ErVoksen")]
    [InlineData("SF_ErVoksen")]
    [InlineData("XMLFile")]
    [InlineData("NUF")]
    [InlineData("X")]
    [InlineData("XFile")]
    [InlineData("ABC1")]
    [InlineData("_Navn")]
    [InlineData("ØreVerdi")]
    public void GetJsonName_WithoutAttribute_IsTheCamelCaseNameOfSystemTextJson(string name)
    {
        var compilation = CSharpCompilation.Create(
            "TestAssembly",
            [CSharpSyntaxTree.ParseText($"public class TestClass {{ public string {name} {{ get; set; }} }}")]
        );
        var property = compilation
            .GetTypeByMetadataName("TestClass")!
            .GetMembers(name)
            .OfType<IPropertySymbol>()
            .Single();

        Assert.Equal(JsonNamingPolicy.CamelCase.ConvertName(name), SourceReaderUtils.GetJsonName(property));
    }
}
