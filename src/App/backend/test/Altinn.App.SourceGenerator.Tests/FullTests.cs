using System.ComponentModel.DataAnnotations;
using System.Reflection;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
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
    public void ModelsWithTheSameLastPartOfTheirNames_EachGetAWrapper()
    {
        var source = """
            #nullable enable

            namespace Altinn.App.Models.Main_M
            {
                public class Main_M
                {
                    public string? Name { get; set; }
                }
            }

            namespace Altinn.App.Models.Sub_M
            {
                public class Sub_M
                {
                    public string? Name { get; set; }
                }
            }
            """;
        var syntax = CSharpSyntaxTree.ParseText(source, path: "models/Models.cs");

        var applicationMetadata = """
            {
                "dataTypes": [
                    { "id": "main", "appLogic": { "classRef": "Altinn.App.Models.Main_M.Main_M" } },
                    { "id": "sub", "appLogic": { "classRef": "Altinn.App.Models.Sub_M.Sub_M" } }
                ]
            }
            """;

        var result = RunFormDataWrapper([syntax], applicationMetadata);

        Assert.Equal(
            [
                "Altinn_App_Models_Main_M_Main_MFormDataWrapper.g.cs",
                "Altinn_App_Models_Sub_M_Sub_MFormDataWrapper.g.cs",
            ],
            result.GeneratedTrees.Select(tree => Path.GetFileName(tree.FilePath)).Order()
        );
    }

    [Fact]
    public void ModelUsedByTwoDataTypes_GetsOneWrapper()
    {
        var source = """
            #nullable enable

            namespace Altinn.App.SourceGenerator.Tests;

            public class Skjema
            {
                public string? Name { get; set; }
            }
            """;
        var syntax = CSharpSyntaxTree.ParseText(source, path: "models/Models.cs");

        var applicationMetadata = """
            {
                "dataTypes": [
                    { "id": "draft", "appLogic": { "classRef": "Altinn.App.SourceGenerator.Tests.Skjema" } },
                    { "id": "final", "appLogic": { "classRef": "Altinn.App.SourceGenerator.Tests.Skjema" } }
                ]
            }
            """;

        var result = RunFormDataWrapper([syntax], applicationMetadata);

        Assert.Single(result.GeneratedTrees);
    }

    [Fact]
    public void CalculatedProperties_OnlyValuesAreReadAndNothingElseStopsTheBuild()
    {
        const string calculated = """
                public string ReadText => "";
                public string? ReadNullableText => null;
                public bool ReadBool => true;
                public bool? ReadNullableBool => null;
                public int ReadInt => 1;
                public long ReadLong => 1;
                public decimal? ReadNullableDecimal => null;
                public double ReadDouble => 1;
                public DateTime ReadDateTime => default;
                public DateTimeOffset? ReadNullableOffset => null;
                public Guid ReadGuid => default;
                public State ReadEnum => default;
                public State? ReadNullableEnum => null;
                public string ReadPrivateSet { get; private set; } = "";
                public string @class => "";

                public DateOnly SkipDateOnly => default;
                public TimeOnly? SkipNullableTimeOnly => null;
                public Place SkipStruct => default;
                public (string, int) SkipTuple => default;
                public object SkipObject => "";
                public Skjema? SkipParent => null;
                public string[] SkipArray => [];
                public List<string?> SkipTexts => [];
                public List<State> SkipEnums => [];
                public List<DateOnly> SkipDates => [];
                public List<Row?>? SkipRows => null;
                public IReadOnlyList<string> SkipReadOnlyList => [];
                public Dictionary<string, string> SkipDictionary => [];
                public ReadOnlySpan<char> SkipSpan => "";
                public static string SkipStatic => "";
                internal string SkipInternal => "";
                public string this[int skip] => "";
                [Obsolete("Not in use", error: true)] public string SkipObsolete => "";
                public string SkipObsoleteGetter { [Obsolete("Not in use")] get => ""; }
                [Experimental("APP001")] public string SkipExperimental => "";
                [BindNever] public string SkipBindNever => "";
                [JsonIgnore] public string SkipIgnored => "";
                [JsonIgnore(Condition = JsonIgnoreCondition.WhenWriting)] public string SkipIgnoredWhenWriting => "";
                [JsonPropertyName("kept")] public string SkipSameNameAsKept => "";
                [JsonPropertyName("a\"b")] public string SkipNameWithQuote => "";
                [JsonPropertyName("a\u2028b")] public string SkipNameWithLineSeparator => "";
            """;
        var source = $$"""
            #nullable enable
            using System;
            using System.Collections.Generic;
            using System.Diagnostics.CodeAnalysis;
            using System.Text.Json.Serialization;
            using Microsoft.AspNetCore.Mvc.ModelBinding;

            namespace Altinn.App.SourceGenerator.Tests;

            public class Skjema
            {
                public string? Kept { get; set; }
                public Details? Details { get; set; }
                public List<Row>? Rows { get; set; }
            {{calculated}}
            }

            public class Details
            {
                public string? Kept { get; set; }
            {{calculated}}
            }

            public class Row
            {
                public string? Kept { get; set; }
            {{calculated}}
            }

            public enum State { Yes, No }

            public struct Place
            {
                public string Name { get; set; }
            }
            """;

        var result = RunFormDataWrapper(
            [CSharpSyntaxTree.ParseText(source, path: "models/Models.cs")],
            """{ "dataTypes": [{ "id": "form", "appLogic": { "classRef": "Altinn.App.SourceGenerator.Tests.Skjema" } }] }"""
        );

        var generated = Assert.Single(result.GeneratedTrees).ToString();
        var read = Regex.Matches(generated, @"=> model\.(Read\w+|@class),").Select(match => match.Groups[1].Value);
        var expected = Regex
            .Matches(calculated, @" (Read[A-Z]\w+|@class) (?:=>|{)")
            .Select(match => match.Groups[1].Value);
        Assert.Equal(expected.Concat(expected).Concat(expected).Order(), read.Order());
        Assert.DoesNotContain("Skip", generated);
        Assert.Equal(6, Regex.Count(generated, @"""class"" when nextOffset|case ""class"""));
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
