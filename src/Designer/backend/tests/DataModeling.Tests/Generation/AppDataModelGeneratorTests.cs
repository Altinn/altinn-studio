#nullable enable
using System;
using System.Globalization;
using System.Linq;
using Altinn.Studio.DataModeling.Generation;
using Xunit;

namespace DataModeling.Tests.Generation;

public class AppDataModelGeneratorTests
{
    private const string ModelName = "model";
    private const string FlatClassRef = "Altinn.App.Models.model";
    private const string SeparateClassRef = "Altinn.App.Models.model.model";

    private const string ModelJsonSchema = """
        {
          "$schema": "https://json-schema.org/draft/2020-12/schema",
          "$id": "model.schema.json",
          "type": "object",
          "@xsdRootElement": "model",
          "properties": { "name": { "type": "string" } }
        }
        """;

    private const string RestrictionsJsonSchema = """
        {
          "$schema": "https://json-schema.org/draft/2020-12/schema",
          "$id": "model.schema.json",
          "type": "object",
          "@xsdRootElement": "model",
          "properties": {
            "temperature": { "type": "number", "minimum": -40.5, "maximum": -0.25 },
            "count": { "type": "integer", "minimum": -10, "maximum": 10 },
            "amount": { "type": "number", "exclusiveMinimum": -1000.75, "exclusiveMaximum": 1000.5 },
            "code": { "type": "string", "minLength": 2, "maxLength": 12 },
            "tags": { "type": "array", "minItems": 1, "maxItems": 5, "items": { "type": "string" } }
          }
        }
        """;

    private static readonly AppDataModelGenerator s_generator = new();

    [Fact]
    public void Generate_NameOfAnotherDataType_RefusedOnlyForANewModel()
    {
        AppDataType[] dataTypes = [new("Model", null)];

        Assert.Throws<DataTypeWithTheSameNameExists>(() =>
            s_generator.Generate(Request(dataTypes) with { RefuseConflictsOfNewModel = true })
        );
        s_generator.Generate(Request(dataTypes));
    }

    [Theory]
    [InlineData(FlatClassRef)]
    [InlineData(SeparateClassRef)]
    public void Generate_ClassOfAnotherDataType_RefusedOnlyForANewModel(string classRef)
    {
        AppDataType[] dataTypes = [new("other", classRef)];

        Assert.Throws<ModelWithTheSameBaseTypeAlreadyExists>(() =>
            s_generator.Generate(Request(dataTypes) with { RefuseConflictsOfNewModel = true })
        );
        s_generator.Generate(Request(dataTypes));
    }

    [Theory]
    [InlineData(FlatClassRef)]
    [InlineData(SeparateClassRef)]
    public void Generate_ExistingDataModel_IsNotRefused(string classRef)
    {
        AppDataType[] dataTypes = [new(ModelName, classRef)];

        AppDataModel dataModel = s_generator.Generate(Request(dataTypes) with { RefuseConflictsOfNewModel = true });

        Assert.Equal(classRef, dataModel.ClassRef);
    }

    [Fact]
    public void Generate_NoDataTypeHasTheFlatClassRef_SeparateNamespace()
    {
        AppDataModel dataModel = s_generator.Generate(Request([new("ref-data-as-pdf", null)]));

        Assert.Equal(SeparateClassRef, dataModel.ClassRef);
        Assert.Contains("namespace Altinn.App.Models.model\n", dataModel.CsharpClasses);
    }

    [Fact]
    public void Generate_ADataTypeHasTheFlatClassRef_FlatNamespace()
    {
        AppDataModel dataModel = s_generator.Generate(Request([new(ModelName, FlatClassRef)]));

        Assert.Equal(FlatClassRef, dataModel.ClassRef);
        Assert.Contains("namespace Altinn.App.Models\n", dataModel.CsharpClasses);
    }

    [Fact]
    public void Generate_Outputs_HaveNoCarriageReturns()
    {
        AppDataModel dataModel = s_generator.Generate(Request([], RestrictionsJsonSchema));

        Assert.DoesNotContain('\r', dataModel.JsonSchema);
        Assert.DoesNotContain('\r', dataModel.CsharpClasses);
        Assert.DoesNotContain('\r', dataModel.Xsd);
    }

    [Fact]
    public void Generate_PatternWithALineBreak_KeepsItsLineBreak()
    {
        const string JsonSchema = """
            {
              "$schema": "https://json-schema.org/draft/2020-12/schema",
              "$id": "model.schema.json",
              "type": "object",
              "@xsdRootElement": "model",
              "properties": { "lines": { "type": "string", "pattern": "^a\r\nb$" } }
            }
            """;
        const string Pattern = "@\"^a\r\nb$\"";

        AppDataModel dataModel = s_generator.Generate(Request([], JsonSchema));

        Assert.Contains(Pattern, dataModel.CsharpClasses);
        Assert.DoesNotContain('\r', dataModel.CsharpClasses.Replace(Pattern, string.Empty));
    }

    [Fact]
    public void Generate_AtTheSameTime_EachCallGetsItsOwnXsd()
    {
        string[] rootElements = ["first", "second", "third", "fourth"];

        string[] xsds = Enumerable
            .Range(0, 200)
            .AsParallel()
            .WithDegreeOfParallelism(rootElements.Length)
            .Select(call =>
            {
                string rootElement = rootElements[call % rootElements.Length];
                string jsonSchema = ModelJsonSchema.Replace(
                    "\"@xsdRootElement\": \"model\"",
                    $"\"@xsdRootElement\": \"{rootElement}\""
                );
                return rootElement + "|" + s_generator.Generate(Request([], jsonSchema)).Xsd;
            })
            .ToArray();

        Assert.All(
            xsds,
            xsd =>
            {
                string[] parts = xsd.Split('|', 2);
                Assert.Contains($"element name=\"{parts[0]}\"", parts[1]);
            }
        );
    }

    [Fact]
    public void Generate_NorwegianCulture_SameAsInvariantCulture()
    {
        AppDataModel invariant = WithCulture(
            CultureInfo.InvariantCulture,
            () => s_generator.Generate(Request([], RestrictionsJsonSchema))
        );
        AppDataModel norwegian = WithCulture(
            CultureInfo.GetCultureInfo("nb-NO"),
            () => s_generator.Generate(Request([], RestrictionsJsonSchema))
        );

        Assert.Equal(invariant.JsonSchema, norwegian.JsonSchema);
        Assert.Equal(invariant.CsharpClasses, norwegian.CsharpClasses);
        Assert.Equal(invariant.Xsd, norwegian.Xsd);
        Assert.Contains("[Range(-40.5, -0.25)]", invariant.CsharpClasses);
    }

    [Fact]
    public void Generate_RestoresTheCulture()
    {
        CultureInfo norwegian = CultureInfo.GetCultureInfo("nb-NO");

        WithCulture(
            norwegian,
            () =>
            {
                s_generator.Generate(Request([], RestrictionsJsonSchema));
                Assert.Equal(norwegian, CultureInfo.CurrentCulture);
                Assert.Equal(norwegian, CultureInfo.CurrentUICulture);
                return 0;
            }
        );
    }

    [Fact]
    public void NormalizeJsonSchema_IsTheJsonSchemaThatGenerateGives()
    {
        AppDataModel dataModel = s_generator.Generate(Request([], RestrictionsJsonSchema));

        Assert.Equal(dataModel.JsonSchema, AppDataModelGenerator.NormalizeJsonSchema(RestrictionsJsonSchema));
    }

    private static AppDataModelRequest Request(AppDataType[] dataTypes, string jsonSchema = ModelJsonSchema) =>
        new(ModelName, jsonSchema, dataTypes, UseNullableReferenceTypes: false);

    private static T WithCulture<T>(CultureInfo culture, Func<T> action)
    {
        CultureInfo originalCulture = CultureInfo.CurrentCulture;
        CultureInfo originalUiCulture = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentCulture = culture;
            CultureInfo.CurrentUICulture = culture;
            return action();
        }
        finally
        {
            CultureInfo.CurrentCulture = originalCulture;
            CultureInfo.CurrentUICulture = originalUiCulture;
        }
    }
}
