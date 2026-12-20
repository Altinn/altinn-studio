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

    // Apps with a generator version before 2 get the same models as before: the expected models without the
    // annotations and initializers for required strings, objects and lists.
    [Theory]
    [InlineData("Model/XmlSchema/Gitea/bokskjema.xsd", "Model/CSharp/Gitea/bokskjema.cs")]
    [InlineData(
        "Model/XmlSchema/Gitea/dihe-redusert-foreldrebetaling-bhg.xsd",
        "Model/CSharp/Gitea/dihe-redusert-foreldrebetaling-bhg.cs"
    )]
    [InlineData("Model/XmlSchema/Gitea/udir-vfkl.xsd", "Model/CSharp/Gitea/udir-vfkl.cs")]
    public void Convert_FromXsdWithVersion1_EqualsExpectedWithoutRequiredReferenceTypes(
        string xsdSchemaPath,
        string expectedCsharpClassPath
    )
    {
        string expectedClasses = SharedResourcesHelper.LoadTestDataAsString(expectedCsharpClassPath);
        string expectedClassesWithoutRequired = WithoutRequiredForReferenceTypes(expectedClasses);
        Assert.NotEqual(expectedClasses.Length, expectedClassesWithoutRequired.Length);

        Given
            .That.XsdSchemaLoaded(xsdSchemaPath)
            .When.LoadedXsdSchemaConvertedToJsonSchema()
            .And.ConvertedJsonSchemaConvertedToModelMetadata()
            .And.ModelMetadataConvertedToCsharpClass(generatorVersion: 1)
            .And.CSharpClassesCompiledToAssembly();

        Assert.DoesNotContain("AllowEmptyStrings", CSharpClasses);
        Assert.DoesNotContain("= new();", CSharpClasses);
        And.GeneratedClassesShouldBeEquivalentTo(expectedClassesWithoutRequired);
    }

    private static string WithoutRequiredForReferenceTypes(string classes)
    {
        string[] lines = classes.Split('\n');
        var kept = new List<string>();
        for (int i = 0; i < lines.Length; i++)
        {
            string line = lines[i].Trim();
            string next = i + 1 < lines.Length ? lines[i + 1] : string.Empty;
            bool requiredString = line == "[Required(AllowEmptyStrings = true)]";
            bool requiredObject = line == "[Required]" && next.Contains("= new();");
            bool requiredList = line.StartsWith("[MinLength(") && next.Contains("public List<");
            if (!requiredString && !requiredObject && !requiredList)
            {
                kept.Add(lines[i]);
            }
        }
        return string.Join('\n', kept);
    }

    // enum, max/min exclusive, fractions are ignored in c# class.
    [Theory]
    [InlineData("Root", "requiredString", 1, false)]
    [InlineData("Root", "requiredString", 2, true)]
    [InlineData("Root", "requiredAttribute", 1, false)]
    [InlineData("Root", "requiredAttribute", 2, true)]
    // Empty text reaches validation as null, so [Required] on text would reject empty text that the XSD allows.
    [InlineData("TextContent", "value", 1, false)]
    [InlineData("TextContent", "value", 2, false)]
    // Empty text breaks a minLength, and a type without a ShouldSerialize method is always in the XML.
    [InlineData("MinLengthText", "value", 1, false)]
    [InlineData("MinLengthText", "value", 2, true)]
    [InlineData("Root", "requiredTextContent", 2, true)]
    [InlineData("Root", "optionalString", 2, false)]
    [InlineData("Root", "optionalAttribute", 2, false)]
    [InlineData("Root", "requiredInt", 1, true)]
    [InlineData("Root", "requiredInt", 2, true)]
    [InlineData("Root", "requiredObject", 1, false)]
    [InlineData("Root", "requiredObject", 2, true)]
    [InlineData("Root", "optionalObject", 2, false)]
    [InlineData("Root", "nillableObject", 2, false)]
    [InlineData("Root", "requiredList", 2, false)]
    public void Convert_RequiredProperty_HasRequiredAttributeOnReferenceTypesFromVersion2(
        string className,
        string propertyName,
        int generatorVersion,
        bool expectRequired
    )
    {
        Given
            .That.XsdSchemaLoaded("Model/XmlSchema/General/RequiredReferenceTypes.xsd")
            .When.LoadedXsdSchemaConvertedToJsonSchema()
            .And.ConvertedJsonSchemaConvertedToModelMetadata()
            .And.ModelMetadataConvertedToCsharpClass(generatorVersion)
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
            .And.ModelMetadataConvertedToCsharpClass(generatorVersion: 2)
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

    // Only one alternative of a choice is in the data, so none of them is required, and none is created up front.
    // Before version 2, a value type in a choice keeps the [Required] it had before.
    [Theory]
    [InlineData("Root", "before", 2, true)]
    [InlineData("Root", "choiceString", 2, false)]
    [InlineData("Root", "choiceInt", 2, false)]
    [InlineData("Root", "choicePerson", 2, false)]
    [InlineData("Root", "optionalChoiceString", 2, false)]
    [InlineData("Root", "optionalChoicePerson", 2, false)]
    [InlineData("Person", "name", 2, true)]
    [InlineData("Root", "choiceInt", 1, true)]
    [InlineData("Root", "choiceString", 1, false)]
    public void Convert_Choice_RequiresNoAlternative(
        string className,
        string propertyName,
        int generatorVersion,
        bool expectRequired
    )
    {
        Given
            .That.XsdSchemaLoaded("Model/XmlSchema/General/RequiredChoice.xsd")
            .When.LoadedXsdSchemaConvertedToJsonSchema()
            .And.ConvertedJsonSchemaConvertedToModelMetadata()
            .And.ModelMetadataConvertedToCsharpClass(generatorVersion)
            .And.CSharpClassesCompiledToAssembly();

        PropertyInfo property = CompiledAssembly
            .GetTypes()
            .Single(type => type.Name == className)
            .GetProperty(propertyName);

        Assert.NotNull(property);
        Assert.Equal(expectRequired, property.GetCustomAttribute<RequiredAttribute>() is not null);
        if (generatorVersion >= 2)
        {
            object root = CreateInstance("Root");
            Assert.Null(GetValue(root, "choicePerson"));
            Assert.Null(GetValue(root, "choiceCompany"));
        }
    }

    [Theory]
    [InlineData("requiredList", 2, 2)]
    [InlineData("requiredStringList", 2, 1)]
    [InlineData("optionalList", 2, null)]
    [InlineData("requiredList", 1, null)]
    public void Convert_RequiredList_HasMinLengthOfMinOccurs(
        string propertyName,
        int generatorVersion,
        int? expectedMinLength
    )
    {
        Given
            .That.XsdSchemaLoaded("Model/XmlSchema/General/RequiredReferenceTypes.xsd")
            .When.LoadedXsdSchemaConvertedToJsonSchema()
            .And.ConvertedJsonSchemaConvertedToModelMetadata()
            .And.ModelMetadataConvertedToCsharpClass(generatorVersion)
            .And.CSharpClassesCompiledToAssembly();

        MinLengthAttribute minLength = CompiledAssembly
            .GetTypes()
            .Single(type => type.Name == "Root")
            .GetProperty(propertyName)
            ?.GetCustomAttribute<MinLengthAttribute>();

        Assert.Equal(expectedMinLength, minLength?.Length);
    }

    [Fact]
    public void Convert_RequiredObject_IsCreatedWithItsParent()
    {
        Given
            .That.XsdSchemaLoaded("Model/XmlSchema/General/RequiredReferenceTypes.xsd")
            .When.LoadedXsdSchemaConvertedToJsonSchema()
            .And.ConvertedJsonSchemaConvertedToModelMetadata()
            .And.ModelMetadataConvertedToCsharpClass(generatorVersion: 2)
            .And.CSharpClassesCompiledToAssembly();

        object root = CreateInstance("Root");
        object requiredObject = GetValue(root, "requiredObject");

        Assert.NotNull(requiredObject);
        Assert.NotNull(GetValue(requiredObject, "address"));
        Assert.Null(GetValue(root, "optionalObject"));
        Assert.Null(GetValue(root, "nillableObject"));
        // The app sets an object with a ShouldSerialize method to null when its text is empty, so it is not created.
        Assert.Null(GetValue(root, "requiredTextContent"));
    }

    // A new form reports the required fields inside a required object, on the paths that components bind to.
    [Fact]
    public void Convert_RequiredObject_ReportsTheRequiredFieldsInsideIt()
    {
        Given
            .That.XsdSchemaLoaded("Model/XmlSchema/General/RequiredReferenceTypes.xsd")
            .When.LoadedXsdSchemaConvertedToJsonSchema()
            .And.ConvertedJsonSchemaConvertedToModelMetadata()
            .And.ModelMetadataConvertedToCsharpClass(generatorVersion: 2)
            .And.CSharpClassesCompiledToAssembly();

        List<string> errors = ValidateRecursively(CreateInstance("Root"), "");

        Assert.Contains("requiredObject.name", errors);
        Assert.Contains("requiredObject.address.street", errors);
        Assert.Contains("requiredTextContent", errors);
        Assert.DoesNotContain(errors, error => error.StartsWith("optionalObject"));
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
            .And.ModelMetadataConvertedToCsharpClass(generatorVersion: 2)
            .And.CSharpClassesCompiledToAssembly();

        const string person = "<name></name><address><street></street></address>";
        const string xml =
            "<Root xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\" requiredAttribute=\"\">"
            + "<requiredString></requiredString><requiredInt>1</requiredInt>"
            + "<textContent orid=\"1234\"></textContent><requiredTextContent orid=\"1234\">x</requiredTextContent>"
            + $"<requiredObject>{person}</requiredObject><nillableObject xsi:nil=\"true\" />"
            + $"<requiredList>{person}</requiredList><requiredList>{person}</requiredList>"
            + "<requiredStringList></requiredStringList></Root>";
        Type rootType = CompiledAssembly.GetTypes().Single(type => type.Name == "Root");
        object root = new XmlSerializer(rootType).Deserialize(new StringReader(xml));
        object textContent = GetValue(root, "textContent");

        Assert.NotNull(textContent);
        Assert.Null(GetValue(textContent, "value"));
        Assert.Empty(ValidateRecursively(root, ""));
    }

    private object CreateInstance(string typeName) =>
        Activator.CreateInstance(CompiledAssembly.GetTypes().Single(type => type.Name == typeName));

    private static object GetValue(object model, string propertyName) =>
        model.GetType().GetProperty(propertyName)?.GetValue(model);

    // Validator.TryValidateObject only checks the object's own properties. The app's validator also checks the
    // objects inside it, except null ones.
    private List<string> ValidateRecursively(object model, string path)
    {
        var results = new List<ValidationResult>();
        Validator.TryValidateObject(model, new ValidationContext(model), results, validateAllProperties: true);
        List<string> errors = results.SelectMany(result => result.MemberNames).Select(name => path + name).ToList();

        foreach (PropertyInfo property in model.GetType().GetProperties())
        {
            object value = property.GetValue(model);
            if (value is System.Collections.IList list)
            {
                for (int i = 0; i < list.Count; i++)
                {
                    if (list[i]?.GetType().Assembly == CompiledAssembly)
                    {
                        errors.AddRange(ValidateRecursively(list[i], $"{path}{property.Name}[{i}]."));
                    }
                }
            }
            else if (value?.GetType().Assembly == CompiledAssembly)
            {
                errors.AddRange(ValidateRecursively(value, $"{path}{property.Name}."));
            }
        }
        return errors;
    }

    [Theory]
    [InlineData("Root", "requiredDate", 1, typeof(string))]
    [InlineData("Root", "requiredDate", 2, typeof(DateOnly?))]
    [InlineData("Root", "optionalDate", 2, typeof(DateOnly?))]
    [InlineData("DateText", "valueNullable", 2, typeof(DateOnly?))]
    [InlineData("DateText", "value", 2, typeof(DateOnly))]
    [InlineData("Root", "dateAttribute", 1, typeof(string))]
    [InlineData("Root", "dateAttribute", 2, typeof(DateOnly?))]
    // Before version 2, an attribute of a value type is not nullable.
    [InlineData("Root", "countAttribute", 1, typeof(int))]
    [InlineData("Root", "countAttribute", 2, typeof(int?))]
    public void Convert_Date_IsDateOnlyFromVersion2(
        string className,
        string propertyName,
        int generatorVersion,
        Type expectedType
    )
    {
        Given
            .That.XsdSchemaLoaded("Model/XmlSchema/General/Dates.xsd")
            .When.LoadedXsdSchemaConvertedToJsonSchema()
            .And.ConvertedJsonSchemaConvertedToModelMetadata()
            .And.ModelMetadataConvertedToCsharpClass(generatorVersion)
            .And.CSharpClassesCompiledToAssembly();

        PropertyInfo property = CompiledAssembly
            .GetTypes()
            .Single(type => type.Name == className)
            .GetProperty(propertyName);

        Assert.NotNull(property);
        Assert.Equal(expectedType, property.PropertyType);
        bool isDate = propertyName != "countAttribute";
        Assert.Equal(
            isDate && expectedType == typeof(string),
            property.GetCustomAttribute<RegularExpressionAttribute>() is not null
        );
    }

    // XmlSerializer reads and writes DateOnly as xs:date.
    [Fact]
    public void Convert_Date_RoundTripsThroughXml()
    {
        Given
            .That.XsdSchemaLoaded("Model/XmlSchema/General/Dates.xsd")
            .When.LoadedXsdSchemaConvertedToJsonSchema()
            .And.ConvertedJsonSchemaConvertedToModelMetadata()
            .And.ModelMetadataConvertedToCsharpClass(generatorVersion: 2)
            .And.CSharpClassesCompiledToAssembly();

        const string xml =
            "<Root dateAttribute=\"2024-02-29\"><requiredDate>2024-05-17</requiredDate>"
            + "<dateText orid=\"1234\">1999-12-31</dateText></Root>";
        Type rootType = CompiledAssembly.GetTypes().Single(type => type.Name == "Root");
        var serializer = new XmlSerializer(rootType);
        object root = serializer.Deserialize(new StringReader(xml));

        Assert.Equal(new DateOnly(2024, 5, 17), GetValue(root, "requiredDate"));
        Assert.Null(GetValue(root, "optionalDate"));
        Assert.Equal(new DateOnly(2024, 2, 29), GetValue(root, "dateAttribute"));
        Assert.Null(GetValue(root, "countAttribute"));
        Assert.Equal(new DateOnly(1999, 12, 31), GetValue(GetValue(root, "dateText"), "valueNullable"));

        var written = new StringWriter();
        serializer.Serialize(written, root);
        Assert.Contains("<requiredDate>2024-05-17</requiredDate>", written.ToString());
        Assert.Contains("dateAttribute=\"2024-02-29\"", written.ToString());
        Assert.Contains(">1999-12-31</dateText>", written.ToString());
        Assert.DoesNotContain("countAttribute", written.ToString());
        Assert.DoesNotContain("optionalDate", written.ToString());

        // JSON has the nullable property under the attribute's name, and nothing of the XML workaround.
        string json = System.Text.Json.JsonSerializer.Serialize(
            root,
            new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web)
        );
        Assert.Contains("\"dateAttribute\":\"2024-02-29\"", json);
        Assert.Contains("\"countAttribute\":null", json);
        Assert.DoesNotContain("XmlValue", json);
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
