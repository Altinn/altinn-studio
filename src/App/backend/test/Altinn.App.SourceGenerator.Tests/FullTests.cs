using System.ComponentModel.DataAnnotations;
using System.Reflection;
using System.Text.Json.Serialization;
using Altinn.App.Analyzers;
using Altinn.App.Core.Helpers.DataModel;
using Altinn.App.Core.Internal.Data;
using CSharpier.Core;
using CSharpier.Core.CSharp;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Newtonsoft.Json.Serialization;
using Xunit.Abstractions;
using DataType = Altinn.Platform.Storage.Interface.Models.DataType;

namespace Altinn.App.SourceGenerator.Tests;

public class FullTests(ITestOutputHelper output)
{
    [Fact]
    public async Task Empty()
    {
        var source = """
            #nullable enable

            namespace Altinn.App.SourceGenerator.Tests;

            public class Skjema
            {}
            """;
        var syntax = CSharpSyntaxTree.ParseText(source, path: "models/Models.cs");

        var applicationMetadata = """
            {
                "$schema": "https://altinncdn.no/toolkits/altinn-app-frontend/4/schemas/json/application/application-metadata.schema.v1.json",
                "id": "ttd/source-generator-test",
                "title": {},
                "org": "ttd",
                "partyTypesAllowed": {},
                "dataTypes": [{
                    "id": "form",
                    "appLogic": {
                        "classRef": "Altinn.App.SourceGenerator.Tests.Skjema"
                    }
                }]
            }

            """;

        await Verify(RunFormDataWrapper([syntax], applicationMetadata));
    }

    [Fact]
    public async Task Run()
    {
        var source = """
            #nullable enable
            using System;
            using System.Collections.Generic;
            using System.ComponentModel.DataAnnotations;
            using System.Text.Json.Serialization;
            using System.Xml.Serialization;
            using Microsoft.AspNetCore.Mvc.ModelBinding;

            namespace Altinn.App.SourceGenerator.Tests;

            public class Skjema
            {
                // Extra properties to test that they get ignored by source generator
                public const string FormDataType = "form";
                public static readonly string FormDataTypeStatic = FormDataType;
                public string FormDataTypeId => FormDataType;

                [JsonPropertyName("skjemanummer")]
                public string? Skjemanummer { get; set; }

                [JsonPropertyName("skjemaversjon")]
                public string? Skjemaversjon { get; set; }

                [JsonPropertyName("skjemainnhold")]
                public List<SkjemaInnhold?>? Skjemainnhold { get; set; }

                [JsonPropertyName("eierAdresse")]
                public Adresse? EierAdresse { get; set; }
            }

            public class SkjemaInnhold
            {
                [JsonPropertyName("altinnRowId")]
                [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
                public Guid AltinnRowId { get; set; }

                [JsonPropertyName("navn")]
                public string? Navn { get; set; }

                [JsonPropertyName("alder")]
                public int? Alder { get; set; }

                [JsonPropertyName("deltar")]
                public bool? Deltar { get; set; }

                [JsonPropertyName("nonNullableInt")]
                public int NonNullableInt { get; set; }

                [JsonPropertyName("adresse")]
                public Adresse? Adresse { get; set; }

                [JsonPropertyName("tidligere-adresse")]
                public List<Adresse>? TidligereAdresse { get; set; }

                [JsonPropertyName("oldXmlValue")]
                public OldXmlValue? OldXmlValue { get; set; }

                [JsonPropertyName("withCollection")]
                public ICollection<Adresse>? WithCollection { get; set; }

                #nullable disable
                // Test that non nullable lists does not cause problems. Old datamodels might have these and they should be supported even if they are not ideal.
                [JsonPropertyName("withListOfString")]
                public List<string> WithListOfString { get; set; }

                [JsonPropertyName("withListOfInt")]
                public List<int> WithListOfInt { get; set; }

                [JsonPropertyName("withListOfNullableInt")]
                public List<int?> ListNullableInt { get; set; }

                #nullable enable

                [JsonPropertyName("withHashSetOfString")]
                public HashSet<string>? WithHashSetOfString { get; set; }

                [JsonPropertyName("withHashSetOfInt")]
                public HashSet<int>? WithHashSetOfInt { get; set; }

                [JsonPropertyName("hashSetAdresse")]
                public HashSet<Adresse>? HashSetAdresse { get; set; }
            }

            public class Adresse
            {
                [JsonPropertyName("altinnRowId")]
                [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
                public Guid AltinnRowId { get; set; }

                [JsonPropertyName("gate")]
                public string? Gate { get; set; }

                [JsonPropertyName("postnummer")]
                public int? Postnummer { get; set; }

                [JsonPropertyName("poststed")]
                public string? Poststed { get; set; }


                // List of string is invalid in altinn datamodels, but might be used for backend purposes and must compile
                [JsonPropertyName("tags")]
                [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
                public List<string>? Tags { get; set; }
            }

            public class OldXmlValue
            {
              [Range(-999999999999999d, 999999999999999d)]
              [Required]
              [XmlIgnore]
              [JsonPropertyName("value")]
              public decimal? valueNullable { get; set; }

              [XmlText]
              [JsonIgnore]
              public decimal value
              {
                get => valueNullable ?? default;
                set
                {
                  this.valueNullable = value;
                }
              }

              [XmlAttribute("orid")]
              [BindNever]
              public string orid { get; set; } = "7117";

            }
            """;
        var syntax = CSharpSyntaxTree.ParseText(source, path: "models/Models.cs");

        var applicationMetadata = """
            {
                "$schema": "https://altinncdn.no/toolkits/altinn-app-frontend/4/schemas/json/application/application-metadata.schema.v1.json",
                "id": "ttd/source-generator-test",
                "title": {},
                "org": "ttd",
                "partyTypesAllowed": {},
                "dataTypes": [{
                    "id": "form",
                    "appLogic": {
                        "classRef": "Altinn.App.SourceGenerator.Tests.Skjema"
                    }
                }]
            }

            """;

        await Verify(RunFormDataWrapper([syntax], applicationMetadata));
    }

    [Fact]
    public void ModelWithAJaggedArray_GetsAWrapperWhereOnlyThatPropertyIsNotSupported()
    {
        var source = """
            #nullable enable
            namespace Altinn.App.SourceGenerator.Tests;

            public class Skjema
            {
                public string? Navn { get; set; }

                // Stored as one base64 string, so a value like a string
                public byte[]? Vedlegg { get; set; }

                public Rad? Rad { get; set; }
            }

            public class Rad
            {
                public byte[]? Innhold { get; set; }
            }

            public class Jagged
            {
                public string? Navn { get; set; }

                public string[][]? Tags { get; set; }

                public string? Init { get; init; }

                [System.Text.Json.Serialization.JsonInclude]
                public Rad? Hidden { get; private set; }
            }
            """;
        var syntax = CSharpSyntaxTree.ParseText(source, path: "models/Models.cs");
        var applicationMetadata = """
            {
                "id": "ttd/source-generator-test",
                "dataTypes": [
                    { "id": "array", "appLogic": { "classRef": "Altinn.App.SourceGenerator.Tests.Jagged" } },
                    { "id": "form", "appLogic": { "classRef": "Altinn.App.SourceGenerator.Tests.Skjema" } }
                ]
            }
            """;

        var runResult = RunFormDataWrapper([syntax], applicationMetadata);

        var result = Assert.Single(runResult.Results);
        Assert.Null(result.Exception);
        Assert.Empty(runResult.Diagnostics);
        Assert.Equal(
            ["JaggedFormDataWrapper.g.cs", "SkjemaFormDataWrapper.g.cs"],
            result.GeneratedSources.Select(s => s.HintName).Order()
        );
        var skjema = result
            .GeneratedSources.Single(s => s.HintName == "SkjemaFormDataWrapper.g.cs")
            .SourceText.ToString();
        Assert.Contains("\"Vedlegg\" when nextOffset is -1 && literalIndex is -1 => model.Vedlegg,", skjema);
        Assert.Contains("\"Innhold\" when nextOffset is -1 && literalIndex is -1 => model.Innhold,", skjema);
        Assert.Contains("Vedlegg = (byte[])data.Vedlegg?.Clone()!,", skjema);
        Assert.DoesNotContain("NotSupportedException", skjema);
        var jagged = result
            .GeneratedSources.Single(s => s.HintName == "JaggedFormDataWrapper.g.cs")
            .SourceText.ToString();
        Assert.Contains("\"Navn\" when nextOffset is -1 && literalIndex is -1 => model.Navn,", jagged);
        Assert.Contains(
            "\"Tags\" => throw new global::System.NotSupportedException(\n                \"Altinn.App.SourceGenerator.Tests.Jagged.Tags is not supported",
            jagged
        );
        Assert.Contains("Tags = CopyThroughJson(data.Tags)!,", jagged);
        Assert.Contains("Init = CopyThroughJson(data.Init)!,", jagged);
        Assert.Contains("_property_Altinn_App_SourceGenerator_Tests_Jagged_Hidden.SetValue(result,", jagged);
    }

    [Fact]
    public void Arrays_AreLists()
    {
        var source = """
            #nullable enable
            using System;
            using System.Text.Json.Serialization;

            namespace Altinn.App.SourceGenerator.Tests;

            public class Skjema
            {
                public string[]? Tags { get; set; }

                public int[]? Tall { get; set; }

                public int?[]? ValgfrieTall { get; set; }

                public Rad?[]? Rader { get; set; }
            }

            public class Rad
            {
                [JsonPropertyName("altinnRowId")]
                public Guid AltinnRowId { get; set; }

                public string? Navn { get; set; }

                public string[]? Tags { get; set; }

                public Adresse[]? Adresser { get; set; }
            }

            public class Adresse
            {
                public string? Gate { get; set; }
            }
            """;
        var syntax = CSharpSyntaxTree.ParseText(source, path: "models/Models.cs");
        var applicationMetadata = """
            {
                "id": "ttd/source-generator-test",
                "dataTypes": [
                    { "id": "form", "appLogic": { "classRef": "Altinn.App.SourceGenerator.Tests.Skjema" } }
                ]
            }
            """;

        // Compiles, and is formatted
        var runResult = RunFormDataWrapper([syntax], applicationMetadata);

        var result = Assert.Single(runResult.Results);
        Assert.Null(result.Exception);
        var code = Assert.Single(result.GeneratedSources).SourceText.ToString();
        Assert.Contains("model.Rader = AddArrayRow(model.Rader, result_Rader);", code);
        Assert.Contains("model.Rader = RemoveArrayRow(model.Rader, literalIndex);", code);
        Assert.Contains("var result = (global::Altinn.App.SourceGenerator.Tests.Rad?[])list.Clone();", code);
        Assert.Contains("return (string[])list.Clone();", code);
        Assert.Contains("SetAltinnRowIds(item, initialize);", code);
    }

    private GeneratorDriverRunResult RunFormDataWrapper(SyntaxTree[] sources, string applicationMetadata)
    {
        var currentAssembly = Assembly.GetAssembly(typeof(Skjema));
        // Get references so that the test compilation can reference system libraries
        IEnumerable<PortableExecutableReference> references = AppDomain
            .CurrentDomain.GetAssemblies()
            .Where(static assembly => !assembly.IsDynamic && !string.IsNullOrWhiteSpace(assembly.Location))
            .Where(assembly => assembly != currentAssembly)
            .Select(static assembly => MetadataReference.CreateFromFile(assembly.Location))
            .Concat([
                MetadataReference.CreateFromFile(typeof(RangeAttribute).Assembly.Location),
                MetadataReference.CreateFromFile(typeof(BindNeverAttribute).Assembly.Location),
                MetadataReference.CreateFromFile(typeof(JsonProperty).Assembly.Location),
                MetadataReference.CreateFromFile(typeof(RequiredAttribute).Assembly.Location),
                MetadataReference.CreateFromFile(typeof(JsonIgnoreAttribute).Assembly.Location),
                MetadataReference.CreateFromFile(typeof(JsonPropertyNameAttribute).Assembly.Location),
                MetadataReference.CreateFromFile(typeof(IFormDataWrapper).Assembly.Location),
                MetadataReference.CreateFromFile(typeof(DataModelException).Assembly.Location),
                MetadataReference.CreateFromFile(typeof(DataType).Assembly.Location),
            ]);

        var compilation = CSharpCompilation.Create(
            "name",
            sources,
            references,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary)
        );
        var generator = new FormDataWrapperGenerator();

        GeneratorDriver driver = CSharpGeneratorDriver.Create(generator);
        driver = driver.AddAdditionalTexts([
            new AdditionalTextImplementation(applicationMetadata, "C:\\temp\\config\\applicationmetadata.json"),
        ]);
        driver = driver.WithUpdatedAnalyzerConfigOptions(new TestAnalyzerConfigOptionsProvider(isAltinnApp: true));
        var results = driver.RunGenerators(compilation);

        var runResult = results.GetRunResult();

        Assert.Empty(compilation.GetDiagnostics());

        // Ensure that the generated code compiles without errors
        var updatedCompilation = compilation.AddSyntaxTrees(runResult.GeneratedTrees);
        var diagnostics = updatedCompilation.GetDiagnostics();
        output.WriteLine(string.Join(Environment.NewLine, diagnostics));
        Assert.Empty(diagnostics);

        // Verify csharpier formatting of the generated code
        // Line length is a bit fiddly because it depends on the length of types
        // but // csharpier-ignore does the trick if needed
        foreach (var generatedTree in runResult.GeneratedTrees)
        {
            var generatedCode = generatedTree.GetText().ToString();
            var formattedCode = CSharpFormatter.Format(
                generatedCode,
                new CodeFormatterOptions() { IncludeGenerated = true, Width = 110 }
            );
            Assert.Empty(formattedCode.CompilationErrors);
            Assert.Equal(formattedCode.Code, generatedCode);
        }

        // Verify the generated code
        return runResult;
    }
}
