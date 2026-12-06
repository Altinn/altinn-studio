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
// has beside it the record Designer writes, which the Go tests read. An invalid file lists the problems it has in
// "# expect: <path> <kind>" lines.
public sealed class AppSpecTests
{
    private const string ExpectPrefix = "# expect: ";
    private const string EnvironmentsSuffix = ".environments.json";

    private static readonly string _fixtures = Path.Combine(AppContext.BaseDirectory, "AppContract", "app-yaml");

    public static TheoryData<string> ValidFiles() => Fixtures("valid");

    public static TheoryData<string> InvalidFiles() => Fixtures("invalid");

    [Theory]
    [MemberData(nameof(ValidFiles))]
    public void Accept_GivesTheSpecOfAValidFileAndItsRecord(string name)
    {
        string path = Path.Combine(_fixtures, "valid", name);

        AppSpecDecision decision = AppSpec.Accept(File.ReadAllText(path));

        AppSpec spec = Assert.IsType<AppSpecDecision.Accepted>(decision).Spec;
        JsonNode expected = JsonNode.Parse(File.ReadAllText(Path.ChangeExtension(path, ".json")))!;
        JsonNode actual = JsonNode.Parse(spec.Record())!;
        Assert.True(JsonNode.DeepEquals(expected, actual), $"{name} gives {actual.ToJsonString()}");
    }

    [Theory]
    [MemberData(nameof(InvalidFiles))]
    public void Accept_RefusesAnInvalidFileWithItsProblems(string name)
    {
        string content = File.ReadAllText(Path.Combine(_fixtures, "invalid", name));
        string[] expected =
        [
            .. content
                .Split('\n')
                .Where(line => line.StartsWith(ExpectPrefix, StringComparison.Ordinal))
                .Select(line => line.Substring(ExpectPrefix.Length).Trim()),
        ];

        AppSpecDecision decision = AppSpec.Accept(content);

        var invalid = Assert.IsType<AppSpecDecision.Refused>(decision);
        Assert.NotEmpty(expected);
        Assert.Equal(expected, invalid.Problems.Select(p => $"{p.Path} {p.Kind}"));
        Assert.All(invalid.Problems, p => Assert.False(string.IsNullOrWhiteSpace(p.Message)));
    }

    [Fact]
    public void Default_IsTheSpecOfTheMinimalFile()
    {
        Assert.Equal(Spec("minimal.yaml"), AppSpec.Default);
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
                AppSpecRecord.WriteSettings(spec.ForEnvironment(RuntimeEnvironment.Parse(environment)))
            )!;
            Assert.True(JsonNode.DeepEquals(settings, actual), $"{environment} gets {actual.ToJsonString()}");
        }
    }

    private static AppSpec Spec(string validFile) =>
        Assert
            .IsType<AppSpecDecision.Accepted>(
                AppSpec.Accept(File.ReadAllText(Path.Combine(_fixtures, "valid", validFile)))
            )
            .Spec;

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
