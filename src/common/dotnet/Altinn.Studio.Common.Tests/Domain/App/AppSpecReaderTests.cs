using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using Altinn.Studio.Common.Domain;
using Altinn.Studio.Common.Domain.App;
using Xunit;

namespace Altinn.Studio.Common.Tests.Domain.App;

// Altinn.Studio.Common has an Assert of its own, which the enclosing namespace would find first.
using Assert = Xunit.Assert;

// The fixtures in src/common/app-contract/testdata/app-yaml are the specification of deployment/app.yaml. A valid file
// has the JSON that Designer records beside it, which the Go module's tests decode. An invalid file lists the problems
// it has in "# expect: <path> <kind>" lines.
public sealed class AppSpecReaderTests
{
    private const string ExpectPrefix = "# expect: ";
    private const string EnvironmentsSuffix = ".environments.json";

    private static readonly string _fixtures = Path.Combine(AppContext.BaseDirectory, "AppContract", "app-yaml");

    public static TheoryData<string> ValidFiles() => Fixtures("valid");

    public static TheoryData<string> InvalidFiles() => Fixtures("invalid");

    [Theory]
    [MemberData(nameof(ValidFiles))]
    public void Read_GivesTheSpecOfAValidFile(string name)
    {
        string path = Path.Combine(_fixtures, "valid", name);

        AppSpecReading reading = Read(File.ReadAllText(path));

        AppSpec spec = Assert.IsType<AppSpecReading.Read>(reading).Spec;
        JsonNode expected = JsonNode.Parse(File.ReadAllText(Path.ChangeExtension(path, ".json")))!;
        JsonNode actual = JsonNode.Parse(AppSpecJson.Write(spec))!;
        Assert.True(JsonNode.DeepEquals(expected, actual), $"{name} gives {actual.ToJsonString()}");
    }

    [Theory]
    [MemberData(nameof(InvalidFiles))]
    public void Read_GivesTheProblemsOfAnInvalidFile(string name)
    {
        string content = File.ReadAllText(Path.Combine(_fixtures, "invalid", name));
        string[] expected =
        [
            .. content
                .Split('\n')
                .Where(line => line.StartsWith(ExpectPrefix, StringComparison.Ordinal))
                .Select(line => line.Substring(ExpectPrefix.Length).Trim()),
        ];

        AppSpecReading reading = Read(content);

        var invalid = Assert.IsType<AppSpecReading.Invalid>(reading);
        Assert.NotEmpty(expected);
        Assert.Equal(expected, invalid.Problems.Select(p => $"{p.Path} {p.Kind}"));
        Assert.All(invalid.Problems, p => Assert.False(string.IsNullOrWhiteSpace(p.Message)));
    }

    [Fact]
    public void Default_IsTheSpecOfTheMinimalFile()
    {
        Assert.Equal(Spec("minimal.yaml"), AppSpec.Default);
    }

    [Fact]
    public void Build_SaysWhenTheAppHasNoFile()
    {
        Assert.IsType<AppSpecReading.Absent>(new AppSpecReader().Build());
    }

    [Theory]
    [InlineData("deployment/app.yaml", true)]
    [InlineData("deployment/App.yaml", false)]
    [InlineData("App/deployment/app.yaml", false)]
    [InlineData("deployment/app.yml", false)]
    public void Accepts_OnlyTheFile(string path, bool accepted)
    {
        Assert.Equal(accepted, new AppSpecReader().Accepts(TestAppSource.Path(path)));
    }

    [Fact]
    public void Read_RefusesAFileThatIsNotUtf8()
    {
        var reader = new AppSpecReader();

        reader.Read(TestAppSource.Path(AppSpec.FilePath), new ReadOnlyMemory<byte>([0x61, 0xff, 0x0a]));

        var invalid = Assert.IsType<AppSpecReading.Invalid>(reader.Build());
        Assert.Equal(AppSpecProblemKind.Syntax, Assert.Single(invalid.Problems).Kind);
    }

    public static TheoryData<string> FilesWithEnvironments() =>
        [
            .. Directory
                .GetFiles(Path.Combine(_fixtures, "valid"), "*" + EnvironmentsSuffix)
                .Select(Path.GetFileName)
                .OfType<string>()
                .Order(StringComparer.Ordinal),
        ];

    // Beside a file with environments is the settings each environment gets, and one the file doesn't name.
    [Theory]
    [MemberData(nameof(FilesWithEnvironments))]
    public void ForEnvironment_GivesTheSettingsInTheFixture(string name)
    {
        AppSpec spec = Spec(name.Replace(EnvironmentsSuffix, ".yaml", StringComparison.Ordinal));
        JsonObject expected = JsonNode.Parse(File.ReadAllText(Path.Combine(_fixtures, "valid", name)))!.AsObject();

        Assert.NotEmpty(expected);
        foreach ((string environment, JsonNode? settings) in expected)
        {
            JsonNode actual = JsonNode.Parse(
                AppSpecJson.WriteSettings(spec.ForEnvironment(RuntimeEnvironment.Parse(environment)))
            )!;
            Assert.True(JsonNode.DeepEquals(settings, actual), $"{environment} gets {actual.ToJsonString()}");
        }
    }

    private static AppSpec Spec(string validFile) =>
        Assert.IsType<AppSpecReading.Read>(Read(File.ReadAllText(Path.Combine(_fixtures, "valid", validFile)))).Spec;

    private static AppSpecReading Read(string content)
    {
        var reader = new AppSpecReader();
        reader.Read(TestAppSource.Path(AppSpec.FilePath), content);
        return reader.Build();
    }

    private static TheoryData<string> Fixtures(string folder)
    {
        IEnumerable<string> names = Directory
            .GetFiles(Path.Combine(_fixtures, folder), "*.yaml")
            .Select(Path.GetFileName)
            .OfType<string>()
            .Order(StringComparer.Ordinal);
        return [.. names];
    }
}
