#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using Altinn.Studio.DataModeling.Generation;
using Xunit;

namespace DataModeling.Tests.Generation;

/// <summary>
/// Compares the generated files with the fixtures in <c>src/Designer/testdata/Model/AppDataModel</c>, byte for
/// byte. Other generators of app data models read the same fixtures. Set the environment variable
/// <c>UPDATE_APP_DATA_MODEL_FIXTURES=true</c> to write the expected files from the generator instead.
/// </summary>
public class AppDataModelGoldenTests
{
    private const string UpdateFixturesVariable = "UPDATE_APP_DATA_MODEL_FIXTURES";

    private static readonly UTF8Encoding s_utf8WithoutBom = new(encoderShouldEmitUTF8Identifier: false);

    private static readonly JsonSerializerOptions s_caseOptions = new() { PropertyNameCaseInsensitive = true };

    public static TheoryData<string, string> Cases()
    {
        var data = new TheoryData<string, string>();
        foreach (string caseDirectory in Directory.GetDirectories(FixturesDirectory()).Order())
        {
            string caseName = Path.GetFileName(caseDirectory);
            data.Add(caseName, "");
            data.Add(caseName, "nb-NO");
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void Generate_GivesTheExpectedBytes(string caseName, string cultureName)
    {
        string caseDirectory = Path.Combine(FixturesDirectory(), caseName);
        TestCase testCase = JsonSerializer.Deserialize<TestCase>(
            File.ReadAllText(Path.Combine(caseDirectory, "case.json")),
            s_caseOptions
        )!;
        var request = new AppDataModelRequest(
            testCase.ModelName,
            File.ReadAllText(Path.Combine(caseDirectory, "input.schema.json")),
            testCase.DataTypes.Select(dataType => new AppDataType(dataType.Id, dataType.ClassRef)).ToList(),
            testCase.UseNullableReferenceTypes
        );

        AppDataModel dataModel = GenerateWithCulture(request, CultureInfo.GetCultureInfo(cultureName));

        var outputs = new Dictionary<string, string>
        {
            ["expected.schema.json"] = dataModel.JsonSchema,
            ["expected.cs"] = dataModel.CsharpClasses,
            ["expected.xsd"] = dataModel.Xsd,
        };
        if (string.Equals(Environment.GetEnvironmentVariable(UpdateFixturesVariable), "true", StringComparison.Ordinal))
        {
            foreach ((string fileName, string output) in outputs)
            {
                File.WriteAllBytes(Path.Combine(caseDirectory, fileName), s_utf8WithoutBom.GetBytes(output));
            }
        }

        foreach ((string fileName, string output) in outputs)
        {
            byte[] expected = File.ReadAllBytes(Path.Combine(caseDirectory, fileName));
            Assert.Equal(s_utf8WithoutBom.GetString(expected), output);
            Assert.Equal(expected, s_utf8WithoutBom.GetBytes(output));
        }
    }

    private static AppDataModel GenerateWithCulture(AppDataModelRequest request, CultureInfo culture)
    {
        CultureInfo originalCulture = CultureInfo.CurrentCulture;
        CultureInfo originalUiCulture = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentCulture = culture;
            CultureInfo.CurrentUICulture = culture;
            return new AppDataModelGenerator().Generate(request);
        }
        finally
        {
            CultureInfo.CurrentCulture = originalCulture;
            CultureInfo.CurrentUICulture = originalUiCulture;
        }
    }

    private static string FixturesDirectory()
    {
        for (
            var directory = new DirectoryInfo(AppContext.BaseDirectory);
            directory is not null;
            directory = directory.Parent
        )
        {
            string fixtures = Path.Combine(directory.FullName, "testdata", "Model", "AppDataModel");
            if (Directory.Exists(fixtures))
            {
                return fixtures;
            }
        }

        throw new DirectoryNotFoundException("Found no testdata/Model/AppDataModel above the test assembly.");
    }

    private sealed record TestCase(string ModelName, bool UseNullableReferenceTypes, List<TestDataType> DataTypes);

    private sealed record TestDataType(string Id, string? ClassRef);
}
