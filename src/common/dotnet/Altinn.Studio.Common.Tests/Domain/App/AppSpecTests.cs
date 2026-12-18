using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using Altinn.Studio.Common.Domain;
using Altinn.Studio.Common.Domain.App;
using Xunit;

namespace Altinn.Studio.Common.Tests.Domain.App;

// Altinn.Studio.Common has an Assert of its own, which the enclosing namespace would find first.
using Assert = Xunit.Assert;

// The fixtures in src/common/app-contract/testdata/app-yaml are the specification of deployment/app.yaml, which the
// tests give the reader as an app's only file. A valid file has beside it the record Designer writes, which the Go
// tests read. An invalid file lists the problems it has in "# expect: <path> <range> <kind> <name>=<value> ..." lines.
// The range is the line and column it starts at and the ones it ends before, such as 7:9-8:15, or - when the problem
// has none. Then comes each value of the case in the order the case declares them, by its name in camel case. A list's
// items are joined with commas, and a value that is empty or has a space or a quote in it is written as a JSON string,
// such as value="2 cores". The YAML parser's own message is left out. A file with an "# org: <code>" line is read as
// the file of an app of that service owner.
public sealed class AppSpecTests
{
    private const string ExpectPrefix = "# expect: ";
    private const string OrgPrefix = "# org: ";
    private const string EnvironmentsSuffix = ".environments.json";

    private static readonly string _fixtures = Path.Combine(AppContext.BaseDirectory, "AppContract", "app-yaml");

    public static TheoryData<string> ValidFiles() => Fixtures("valid");

    public static TheoryData<string> InvalidFiles() => Fixtures("invalid");

    [Theory]
    [MemberData(nameof(ValidFiles))]
    public void Read_GivesTheSpecOfAValidFileAndItsRecord(string name)
    {
        string path = Path.Combine(_fixtures, "valid", name);

        AppSpec spec = TestAppSource.Spec(Text(path));

        JsonNode expected = JsonNode.Parse(File.ReadAllText(Path.ChangeExtension(path, ".json")))!;
        JsonNode actual = JsonNode.Parse(spec.Record())!;
        Assert.True(JsonNode.DeepEquals(expected, actual), $"{name} gives {actual.ToJsonString()}");
    }

    [Theory]
    [MemberData(nameof(InvalidFiles))]
    public void Read_GivesTheProblemsOfAnInvalidFile(string name)
    {
        string content = Text(Path.Combine(_fixtures, "invalid", name));
        string[] expected =
        [
            .. content
                .Split('\n')
                .Where(line => line.StartsWith(ExpectPrefix, StringComparison.Ordinal))
                .Select(line => line.Substring(ExpectPrefix.Length).Trim()),
        ];

        var invalid = Assert.IsType<AppSpecFile.Present.Invalid>(TestAppSource.SpecFile(content, OrgOf(content)));
        Assert.NotEmpty(expected);
        Assert.Equal(expected, invalid.Problems.Select(Line));
    }

    // The YAML library builds its tree by recursion, so a file this deep used up the stack and ended the process.
    [Fact]
    public void Read_RefusesAFileNestedTooDeepToBuildItsTree()
    {
        string content = "spec: " + new string('[', 200_000);

        var invalid = Assert.IsType<AppSpecFile.Present.Invalid>(TestAppSource.SpecFile(content));

        Assert.Equal("/ 1:38-1:38 TooDeep maxDepth=32", Line(Assert.Single(invalid.Problems)));
    }

    // The build writes the record in one argument, which Linux takes up to 128 KiB of.
    [Theory]
    [InlineData(200, true)]
    [InlineData(300, false)]
    public void Read_RefusesAFileWhoseRecordIsTooLargeForTheBuild(int secrets, bool valid)
    {
        string names = string.Concat(
            Enumerable
                .Range(0, secrets)
                .Select(i => $"\n      - {i.ToString("D5", CultureInfo.InvariantCulture)}{new string('x', 122)}")
        );
        string content = $"apiVersion: altinn.studio/v1\nkind: App\nspec:\n  secrets:\n    names:{names}\n";

        AppSpecFile.Present file = TestAppSource.SpecFile(content);

        if (valid)
        {
            Assert.IsType<AppSpecFile.Present.Valid>(file);
            return;
        }

        var invalid = Assert.IsType<AppSpecFile.Present.Invalid>(file);
        Assert.Equal("/ - RecordTooLarge maxKibibytes=32", Line(Assert.Single(invalid.Problems)));
    }

    // The writer writes what the upgrade decides, so every file it writes reads as the spec it was given.
    [Theory]
    [MemberData(nameof(ValidFiles))]
    public void Write_GivesAFileThatReadsAsTheSameSpec(string name)
    {
        AppSpec spec = Spec(name);

        string written = AppSpecWriter.Write(spec);

        Assert.Equal(spec.Record(), TestAppSource.Spec(written).Record());
    }

    [Fact]
    public void Write_WritesBlockStyleAndQuotesWhatIsNotPlainText()
    {
        AppSpec spec = TestAppSource.Spec(
            """
            apiVersion: altinn.studio/v1
            kind: App
            spec:
              scaling:
                vertical: { fixed: { cpu: 1, memory: 512Mi } }
              secrets: { names: [] }
              identity: { azure: { clientId: 0f8fad5b-d9cb-469f-a165-70867728950e } }
              routes: { paths: [/api/] }
              environments:
                tt02: { secrets: { names: [Yes, Shared-ApiKey] } }
            """
        );

        Assert.Equal(
            """
            apiVersion: altinn.studio/v1
            kind: App
            spec:
              scaling:
                vertical:
                  fixed:
                    cpu: "1"
                    memory: 512Mi
              secrets:
                names: []
              identity:
                azure:
                  clientId: 0f8fad5b-d9cb-469f-a165-70867728950e
              routes:
                paths:
                  - /api/
              environments:
                tt02:
                  secrets:
                    names:
                      - "Yes"
                      - Shared-ApiKey

            """.ReplaceLineEndings("\n"),
            AppSpecWriter.Write(spec)
        );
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

    // A host shows the message after the path, so it says what is wrong with the values that explain it.
    [Theory]
    [MemberData(nameof(InvalidFiles))]
    public void Message_SaysWhatIsWrongWithTheProblemsValues(string name)
    {
        string content = Text(Path.Combine(_fixtures, "invalid", name));
        var invalid = Assert.IsType<AppSpecFile.Present.Invalid>(TestAppSource.SpecFile(content, OrgOf(content)));

        Assert.All(
            invalid.Problems,
            problem =>
            {
                Assert.EndsWith(".", problem.Message, StringComparison.Ordinal);
                foreach (string value in Values(problem))
                {
                    Assert.Contains(value, problem.Message, StringComparison.Ordinal);
                }
            }
        );
    }

    // A path is under another only from a whole name on, and the path of the service owner's apps is refused only when
    // the reader knows the service owner.
    [Fact]
    public void Read_TakesAPathOutsideThePathsOfTheAppsAndTheRuntime()
    {
        string content =
            "apiVersion: altinn.studio/v1\nkind: App\nspec:\n  routes:\n    paths: [/ttdx/, /runtimes/, /api/ttd/]\n";
        string ofApps = "apiVersion: altinn.studio/v1\nkind: App\nspec:\n  routes:\n    paths: [/ttd/api/]\n";

        Assert.IsType<AppSpecFile.Present.Valid>(TestAppSource.SpecFile(content, ServiceOwnerCode.Parse("ttd")));
        Assert.IsType<AppSpecFile.Present.Valid>(TestAppSource.SpecFile(ofApps));
        Assert.IsType<AppSpecFile.Present.Valid>(TestAppSource.SpecFile(ofApps, ServiceOwnerCode.Parse("other")));
    }

    [Fact]
    public void Message_GivesTheBoundsOfANumberOutOfRange()
    {
        string content =
            "apiVersion: altinn.studio/v1\nkind: App\nspec:\n  scaling:\n    horizontal:\n      fixed:\n        replicas: 99\n";

        var invalid = Assert.IsType<AppSpecFile.Present.Invalid>(TestAppSource.SpecFile(content));

        var problem = Assert.IsType<AppSpecProblem.OutOfRange>(Assert.Single(invalid.Problems));
        Assert.Equal("99 is not allowed here. Write a number from 0 to 50.", problem.Message);
    }

    private static ServiceOwnerCode? OrgOf(string content) =>
        content.Split('\n').FirstOrDefault(line => line.StartsWith(OrgPrefix, StringComparison.Ordinal)) is { } line
            ? ServiceOwnerCode.Parse(line.Substring(OrgPrefix.Length).Trim())
            : null;

    // What a problem holds that is not one of its values: the parser's own words, the kind of YAML problem, which the
    // message words, and the message.
    private static readonly HashSet<string> _notValues =
    [
        nameof(AppSpecProblem.NotYaml.ParserMessage),
        nameof(AppSpecProblem.NotYaml.Reason),
        nameof(AppSpecProblem.Message),
    ];

    private static IEnumerable<string> Values(AppSpecProblem problem)
    {
        foreach (
            PropertyInfo property in problem
                .GetType()
                .GetProperties(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
                .Where(p => !_notValues.Contains(p.Name))
        )
        {
            switch (property.GetValue(problem))
            {
                case IEnumerable<string> items:
                    foreach (string item in items)
                    {
                        yield return item;
                    }

                    break;
                case IFormattable formattable:
                    yield return formattable.ToString(null, CultureInfo.InvariantCulture);
                    break;
                case { } other:
                    yield return other.ToString()!;
                    break;
            }
        }
    }

    private static string Line(AppSpecProblem problem)
    {
        string range = problem.Range is { Start: var start, End: var end }
            ? string.Create(CultureInfo.InvariantCulture, $"{start.Line}:{start.Column}-{end.Line}:{end.Column}")
            : "-";
        var parts = new List<string> { problem.Path, range, problem.GetType().Name };
        PropertyInfo[] values = problem
            .GetType()
            .GetProperties(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly);
        foreach (
            PropertyInfo value in values.Where(v =>
                v.Name is not nameof(AppSpecProblem.NotYaml.ParserMessage) and not nameof(AppSpecProblem.Message)
            )
        )
        {
            string text = value.GetValue(problem) switch
            {
                IEnumerable<string> items => string.Join(",", items),
                IFormattable formattable => formattable.ToString(null, CultureInfo.InvariantCulture),
                var other => other?.ToString() ?? string.Empty,
            };
            if (text.Length == 0 || text.Any(c => c is ' ' or '"'))
            {
                text = JsonSerializer.Serialize(text);
            }

            parts.Add($"{char.ToLowerInvariant(value.Name[0])}{value.Name.Substring(1)}={text}");
        }

        return string.Join(" ", parts);
    }

    private static AppSpec Spec(string validFile) =>
        TestAppSource.Spec(Text(Path.Combine(_fixtures, "valid", validFile)));

    // The file as it is, with a byte order mark kept, which File.ReadAllText would drop.
    private static string Text(string path) => System.Text.Encoding.UTF8.GetString(File.ReadAllBytes(path));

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
