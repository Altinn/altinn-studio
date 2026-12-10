using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Altinn.Studio.DataModeling.Converter.Csharp;
using Altinn.Studio.DataModeling.Generation;
using Altinn.Studio.StudioctlServer.Studioctl.DataModels;

namespace Studioctl.Tests.DataModels;

/// <summary>
/// Checks studioctl's data model files against the fixtures that Designer's generator is tested with, so that both
/// write the same bytes.
/// </summary>
public sealed class DesignerParityTests
{
    private static readonly JsonSerializerOptions _caseOptions = new() { PropertyNameCaseInsensitive = true };

    public static TheoryData<string, string> Cases()
    {
        var data = new TheoryData<string, string>();
        foreach (var caseDirectory in Directory.GetDirectories(TestData("AppDataModel")).Order(StringComparer.Ordinal))
        {
            data.Add(Path.GetFileName(caseDirectory), "");
            data.Add(Path.GetFileName(caseDirectory), "nb-NO");
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public async Task Generate_WritesTheBytesDesignerWrites(string caseName, string cultureName)
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var caseDirectory = Path.Combine(TestData("AppDataModel"), caseName);
        var testCase =
            JsonSerializer.Deserialize<TestCase>(
                await File.ReadAllTextAsync(Path.Combine(caseDirectory, "case.json"), cancellationToken),
                _caseOptions
            ) ?? throw new InvalidDataException($"{caseName}/case.json is empty");
        using var app = new DataModelApp(metadata: Metadata(testCase.DataTypes));
        app.WriteSettings(
            new JsonObject { ["useNullableReferenceTypes"] = testCase.UseNullableReferenceTypes }.ToJsonString()
        );
        app.WriteBytes(
            $"App/models/{testCase.ModelName}.schema.json",
            await File.ReadAllBytesAsync(Path.Combine(caseDirectory, "input.schema.json"), cancellationToken)
        );

        var result = await WithCulture(CultureInfo.GetCultureInfo(cultureName), () => app.Generate(testCase.ModelName));

        Assert.Equal(AppDataModelGenerateResultKind.Completed, result.Kind);
        Assert.Null(Assert.Single(result.Models).Error);
        foreach (
            var (expected, actual) in new[]
            {
                ("expected.schema.json", $"{testCase.ModelName}.schema.json"),
                ("expected.cs", $"{testCase.ModelName}.cs"),
                ("expected.xsd", $"{testCase.ModelName}.xsd"),
            }
        )
        {
            Assert.Equal(
                await File.ReadAllBytesAsync(Path.Combine(caseDirectory, expected), cancellationToken),
                app.ReadBytes($"App/models/{actual}")
            );
        }
    }

    public static TheoryData<string> Schemas()
    {
        var data = new TheoryData<string>();
        foreach (var folder in new[] { "General", "Seres" })
        {
            foreach (
                var schema in Directory.GetFiles(TestData("JsonSchema", folder), "*.json").Order(StringComparer.Ordinal)
            )
                data.Add(Path.GetRelativePath(TestData("JsonSchema"), schema).Replace('\\', '/'));
        }

        return data;
    }

    /// <summary>
    /// Designer's schemas compile under studioctl's Roslyn and reference assemblies. Some of them cannot be converted
    /// for other reasons, which is not what this checks.
    /// </summary>
    [Theory]
    [MemberData(nameof(Schemas))]
    public void Generate_DesignerSchema_CompilesItsCsharp(string schema)
    {
        var request = new AppDataModelRequest(
            "model",
            File.ReadAllText(Path.Combine(TestData("JsonSchema"), schema)),
            [],
            UseNullableReferenceTypes: false
        );

        try
        {
            new AppDataModelGenerator().Generate(request);
        }
        catch (CsharpCompilationException ex)
        {
            Assert.Fail($"{ex.Message}\n{string.Join('\n', ex.CustomErrorMessages)}");
        }
        catch (Exception ex) when (ex is not Xunit.Sdk.XunitException)
        {
            TestContext.Current.SendDiagnosticMessage($"{schema}: {ex.GetType().Name}: {ex.Message}");
        }
    }

    private static string Metadata(List<TestDataType> dataTypes)
    {
        var array = new JsonArray();
        foreach (var dataType in dataTypes)
        {
            var node = new JsonObject { ["id"] = dataType.Id };
            if (dataType.ClassRef is not null)
                node["appLogic"] = new JsonObject { ["classRef"] = dataType.ClassRef };
            array.Add(node);
        }

        return new JsonObject { ["id"] = "ttd/app", ["dataTypes"] = array }.ToJsonString(
            new JsonSerializerOptions { WriteIndented = true }
        );
    }

    private static async Task<T> WithCulture<T>(CultureInfo culture, Func<Task<T>> run)
    {
        var originalCulture = CultureInfo.CurrentCulture;
        var originalUiCulture = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentCulture = culture;
            CultureInfo.CurrentUICulture = culture;
            return await run();
        }
        finally
        {
            CultureInfo.CurrentCulture = originalCulture;
            CultureInfo.CurrentUICulture = originalUiCulture;
        }
    }

    /// <summary>
    /// A folder in Designer's <c>src/Designer/testdata/Model</c>, found from the test assembly up to the repository
    /// root.
    /// </summary>
    private static string TestData(params string[] path)
    {
        for (
            var directory = new DirectoryInfo(AppContext.BaseDirectory);
            directory is not null;
            directory = directory.Parent
        )
        {
            var model = Path.Combine([directory.FullName, "src", "Designer", "testdata", "Model", .. path]);
            if (Directory.Exists(model))
                return model;
        }

        throw new DirectoryNotFoundException(
            $"Found no src/Designer/testdata/Model/{string.Join('/', path)} above {AppContext.BaseDirectory}."
        );
    }

    private sealed record TestCase(string ModelName, bool UseNullableReferenceTypes, List<TestDataType> DataTypes);

    private sealed record TestDataType(string Id, string? ClassRef);
}
