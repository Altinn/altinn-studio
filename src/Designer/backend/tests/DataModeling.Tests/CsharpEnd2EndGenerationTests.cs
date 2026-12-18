using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Xml.Serialization;
using Altinn.Studio.DataModeling.Converter.Csharp;
using DataModeling.Tests.Assertions;
using DataModeling.Tests.BaseClasses;
using DataModeling.Tests.TestDataClasses;
using SharedResources.Tests;
using Xunit;
using Xunit.Abstractions;

namespace DataModeling.Tests;

public class CsharpEnd2EndGenerationTests : CsharpModelConversionTestsBase<CsharpEnd2EndGenerationTests>
{
    private readonly ITestOutputHelper _testOutput;

    public CsharpEnd2EndGenerationTests(ITestOutputHelper testOutput)
    {
        _testOutput = testOutput;
    }

    [Theory]
    [ClassData(typeof(CSharpEnd2EndTestData))]
    public void Convert_FromXsd_Should_EqualExpected(string xsdSchemaPath, string expectedCsharpClassPath)
    {
        Given
            .That.XsdSchemaLoaded(xsdSchemaPath)
            .When.LoadedXsdSchemaConvertedToJsonSchema()
            .And.ConvertedJsonSchemaConvertedToModelMetadata()
            .And.ModelMetadataConvertedToCsharpClass()
            .And.CSharpClassesCompiledToAssembly();

        Assert.NotNull(CompiledAssembly);

        And.GeneratedClassesShouldBeEquivalentToExpected(expectedCsharpClassPath);
    }

    // Apps created before useRequiredForReferenceTypes existed get the same models as before: the expected models
    // without [Required] on strings.
    [Theory]
    [InlineData("Model/XmlSchema/Gitea/bokskjema.xsd", "Model/CSharp/Gitea/bokskjema.cs")]
    [InlineData(
        "Model/XmlSchema/Gitea/dihe-redusert-foreldrebetaling-bhg.xsd",
        "Model/CSharp/Gitea/dihe-redusert-foreldrebetaling-bhg.cs"
    )]
    [InlineData("Model/XmlSchema/Gitea/udir-vfkl.xsd", "Model/CSharp/Gitea/udir-vfkl.cs")]
    public void Convert_FromXsdWithoutRequiredForReferenceTypes_EqualsExpectedWithoutRequiredStrings(
        string xsdSchemaPath,
        string expectedCsharpClassPath
    )
    {
        string expectedClasses = SharedResourcesHelper.LoadTestDataAsString(expectedCsharpClassPath);
        string expectedClassesWithoutRequiredStrings = string.Join(
            '\n',
            expectedClasses.Split('\n').Where(line => line.Trim() != "[Required(AllowEmptyStrings = true)]")
        );
        Assert.NotEqual(expectedClasses.Length, expectedClassesWithoutRequiredStrings.Length);

        Given
            .That.XsdSchemaLoaded(xsdSchemaPath)
            .When.LoadedXsdSchemaConvertedToJsonSchema()
            .And.ConvertedJsonSchemaConvertedToModelMetadata()
            .And.ModelMetadataConvertedToCsharpClass(useRequiredForReferenceTypes: false)
            .And.CSharpClassesCompiledToAssembly();

        Assert.DoesNotContain("AllowEmptyStrings", CSharpClasses);
        And.GeneratedClassesShouldBeEquivalentTo(expectedClassesWithoutRequiredStrings);
    }

    // enum, max/min exclusive, fractions are ignored in c# class.
    [Theory]
    [InlineData("Root", "requiredString", false, false)]
    [InlineData("Root", "requiredString", true, true)]
    [InlineData("Root", "requiredAttribute", false, false)]
    [InlineData("Root", "requiredAttribute", true, true)]
    // Empty text reaches validation as null, so [Required] on text would reject empty text that the XSD allows.
    [InlineData("TextContent", "value", false, false)]
    [InlineData("TextContent", "value", true, false)]
    [InlineData("Root", "optionalString", true, false)]
    [InlineData("Root", "optionalAttribute", true, false)]
    [InlineData("Root", "requiredInt", false, true)]
    [InlineData("Root", "requiredInt", true, true)]
    public void Convert_RequiredProperty_HasRequiredAttributeOnReferenceTypesOnlyWhenEnabled(
        string className,
        string propertyName,
        bool useRequiredForReferenceTypes,
        bool expectRequired
    )
    {
        Given
            .That.XsdSchemaLoaded("Model/XmlSchema/General/RequiredReferenceTypes.xsd")
            .When.LoadedXsdSchemaConvertedToJsonSchema()
            .And.ConvertedJsonSchemaConvertedToModelMetadata()
            .And.ModelMetadataConvertedToCsharpClass(useRequiredForReferenceTypes)
            .And.CSharpClassesCompiledToAssembly();

        PropertyInfo property = CompiledAssembly
            .GetTypes()
            .Single(type => type.Name == className)
            .GetProperty(propertyName);

        Assert.NotNull(property);
        Assert.Equal(expectRequired, property.GetCustomAttribute<RequiredAttribute>() is not null);
    }

    [Theory]
    [InlineData("Root", "requiredString")]
    [InlineData("Root", "requiredAttribute")]
    public void Convert_RequiredString_AllowsEmptyStringAsTheXsdDoes(string className, string propertyName)
    {
        Given
            .That.XsdSchemaLoaded("Model/XmlSchema/General/RequiredReferenceTypes.xsd")
            .When.LoadedXsdSchemaConvertedToJsonSchema()
            .And.ConvertedJsonSchemaConvertedToModelMetadata()
            .And.ModelMetadataConvertedToCsharpClass(useRequiredForReferenceTypes: true)
            .And.CSharpClassesCompiledToAssembly();

        RequiredAttribute required = CompiledAssembly
            .GetTypes()
            .Single(type => type.Name == className)
            .GetProperty(propertyName)
            ?.GetCustomAttribute<RequiredAttribute>();

        Assert.NotNull(required);
        Assert.True(required.AllowEmptyStrings);
        Assert.True(required.IsValid(""));
        Assert.False(required.IsValid(null));
    }

    // XmlSerializer reads empty text as null, so the generated annotations must accept null where the XSD allows
    // empty text.
    [Fact]
    public void Convert_RequiredReferenceTypes_ValidatesXmlThatIsValidAgainstTheXsd()
    {
        Given
            .That.XsdSchemaLoaded("Model/XmlSchema/General/RequiredReferenceTypes.xsd")
            .When.LoadedXsdSchemaConvertedToJsonSchema()
            .And.ConvertedJsonSchemaConvertedToModelMetadata()
            .And.ModelMetadataConvertedToCsharpClass(useRequiredForReferenceTypes: true)
            .And.CSharpClassesCompiledToAssembly();

        const string xml =
            "<Root requiredAttribute=\"\"><requiredString></requiredString><requiredInt>1</requiredInt>"
            + "<textContent orid=\"1234\"></textContent></Root>";
        Type rootType = CompiledAssembly.GetTypes().Single(type => type.Name == "Root");
        object root = new XmlSerializer(rootType).Deserialize(new StringReader(xml));
        object textContent = rootType.GetProperty("textContent")?.GetValue(root);

        Assert.NotNull(textContent);
        Assert.Null(textContent.GetType().GetProperty("value")?.GetValue(textContent));
        foreach (object model in new[] { root, textContent })
        {
            var errors = new List<ValidationResult>();
            Validator.TryValidateObject(model, new ValidationContext(model), errors, validateAllProperties: true);
            Assert.Empty(errors);
        }
    }

    [Theory]
    [ClassData(typeof(CSharpE2ERestrictionsTestData))]
    public void Convert_CSharpClass_ShouldContainRestriction(
        string xsdSchemaPath,
        string propertyName,
        string expectedPropertyType,
        string restrictionString
    )
    {
        Given
            .That.XsdSchemaLoaded(xsdSchemaPath)
            .When.LoadedXsdSchemaConvertedToJsonSchema()
            .And.ConvertedJsonSchemaConvertedToModelMetadata()
            .And.ModelMetadataConvertedToCsharpClass()
            .And.CSharpClassesCompiledToAssembly();

        Assert.NotNull(CompiledAssembly);

        And.PropertyShouldHaveDefinedTypeAndContainAnnotation(
            "Root",
            propertyName,
            expectedPropertyType,
            restrictionString
        );
    }

    [Theory]
    [InlineData("Model/JsonSchema/General/NonXsdContextSchema.json", "root", "arrayWithProps")]
    public void JsonSchemaShouldConvertToXsdAndCSharp(string jsonSchemaPath, params string[] typesCreated)
    {
        Given
            .That.JsonSchemaLoaded(jsonSchemaPath)
            .When.LoadedJsonSchemaConvertedToModelMetadata()
            .And.ModelMetadataConvertedToCsharpClass()
            .And.CSharpClassesCompiledToAssembly();

        Assert.NotNull(CompiledAssembly);

        And.ClassesShouldBeGenerated(typesCreated).And.When.LoadedJsonSchemaConvertedToXsdSchema();

        Assert.NotNull(ConvertedXsdSchema);
    }

    [Theory]
    [InlineData("Model/JsonSchema/General/StringUriFormat.json")]
    public void JsonSchemaWithStringFieldInUriFormatShouldConvertToCSharp(string jsonSchemaPath)
    {
        Given
            .That.JsonSchemaLoaded(jsonSchemaPath)
            .When.LoadedJsonSchemaConvertedToModelMetadata()
            .And.ModelMetadataConvertedToCsharpClass()
            .And.CSharpClassesCompiledToAssembly();

        Assert.NotNull(CompiledAssembly);
    }

    // The header marks the file as generated code, so IDEs and code-style analyzers do not flag the
    // using directives an app with implicit usings no longer needs. The directives themselves stay,
    // since the file must also compile in an app without implicit usings.
    [Theory]
    [InlineData("Model/JsonSchema/General/NonXsdContextSchema.json")]
    public void GeneratedClassesStartWithAnAutoGeneratedHeader_AndKeepTheirUsings(string jsonSchemaPath)
    {
        Given
            .That.JsonSchemaLoaded(jsonSchemaPath)
            .When.LoadedJsonSchemaConvertedToModelMetadata()
            .And.ModelMetadataConvertedToCsharpClass();

        Assert.StartsWith("// <auto-generated>", CSharpClasses);
        Assert.Contains("// </auto-generated>\n#nullable", CSharpClasses.Replace("\r\n", "\n"));
        Assert.Contains("using System;", CSharpClasses);
        Assert.Contains("using System.Collections.Generic;", CSharpClasses);
    }

    private void GeneratedClassesShouldBeEquivalentToExpected(
        string expectedCsharpClassPath,
        bool overwriteExpected = false
    )
    {
        string expectedClasses = SharedResourcesHelper.LoadTestDataAsString(expectedCsharpClassPath);

        _testOutput.WriteLine("Expected classes");
        _testOutput.WriteLine(expectedClasses);
        _testOutput.WriteLine("Generated classes");
        _testOutput.WriteLine(CSharpClasses);

        // Save the current generated classes to the expected file so they can be compared with git diff.
        if (overwriteExpected)
        {
            SharedResourcesHelper.WriteUpdatedTestData(expectedCsharpClassPath, CSharpClasses);
        }

        GeneratedClassesShouldBeEquivalentTo(expectedClasses);
    }

    private void GeneratedClassesShouldBeEquivalentTo(string expectedClasses)
    {
        var expectedAssembly = Compiler.CompileToAssembly(expectedClasses);

        // Compare root types.
        var newType = CompiledAssembly
            .GetTypes()
            .Single(type => type.CustomAttributes.Any(att => att.AttributeType == typeof(XmlRootAttribute)));
        var oldType = expectedAssembly.GetType(newType.FullName);
        Assert.NotNull(oldType);

        TypeAssertions.IsEquivalentTo(oldType, newType);
    }

    private void PropertyShouldHaveDefinedTypeAndContainAnnotation(
        string className,
        string propertyName,
        string propertyType,
        string annotationString
    )
    {
        var type = CompiledAssembly.GetTypes().Single(type => type.Name == className);
        TypeAssertions.PropertyShouldContainCustomAnnotationAndHaveTypeType(
            type,
            propertyName,
            propertyType,
            annotationString
        );
    }

    private CsharpEnd2EndGenerationTests ClassesShouldBeGenerated(string[] classNames)
    {
        foreach (string className in classNames)
        {
            var type = CompiledAssembly.GetTypes().Single(type => type.Name == className);

            Assert.NotNull(type);
        }
        return this;
    }
}
