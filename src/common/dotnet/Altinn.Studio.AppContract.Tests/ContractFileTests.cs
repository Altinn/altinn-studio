using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using Json.Schema;
using Xunit;

namespace Altinn.Studio.AppContract.Tests;

public sealed class ContractFileTests
{
    private static readonly JsonNode _contract = JsonNode.Parse(ContractFiles.Read("app-contract.json"))!;

    [Fact]
    public void ContractFile_FollowsItsSchema()
    {
        var options = new EvaluationOptions { OutputFormat = OutputFormat.List };
        options.SchemaRegistry.Register(JsonSchema.FromText(ContractFiles.Read("app.schema.json")));
        JsonSchema schema = JsonSchema.FromText(ContractFiles.Read("app-contract.schema.json"));

        EvaluationResults results = schema.Evaluate(_contract, options);

        Assert.True(results.IsValid, string.Join(Environment.NewLine, Errors(results)));
    }

    [Fact]
    public void Schemas_AreValidJsonSchemas()
    {
        JsonSchema metaSchema = MetaSchemas.Draft202012;
        foreach (string name in new[] { "app-contract.schema.json", "app.schema.json" })
        {
            EvaluationResults results = metaSchema.Evaluate(
                JsonNode.Parse(ContractFiles.Read(name)),
                new EvaluationOptions { OutputFormat = OutputFormat.List }
            );

            Assert.True(results.IsValid, $"{name}: {string.Join(Environment.NewLine, Errors(results))}");
        }
    }

    [Fact]
    public void RuntimeVersions_AreInAscendingOrderAndEachOnce()
    {
        long[] versions = [.. RuntimeVersions().Select(v => v["version"]!.GetValue<long>())];

        Assert.Equal(versions.Order().Distinct(), versions);
    }

    [Fact]
    public void Setups_GiveOnlyStartupValuesTheContractDefines()
    {
        var defined = _contract["startupValues"]!.AsObject().Select(v => v.Key).ToHashSet(StringComparer.Ordinal);

        foreach (JsonNode version in RuntimeVersions())
        {
            foreach (JsonNode? name in version["setup"]!["startupValues"]!.AsArray())
            {
                Assert.Contains(name!.GetValue<string>(), defined);
            }
        }
    }

    [Fact]
    public void Setups_GiveTheRuntimeDirectoryAndItsStartupValueTogether()
    {
        foreach (JsonNode version in RuntimeVersions())
        {
            string[] startupValues = Strings(version["setup"]!["startupValues"]);
            Assert.Equal(
                Strings(version["setup"]!["runtimeDirectory"]).Length > 0,
                startupValues.Contains("ALTINN_RUNTIME_DIRECTORY")
            );
            Assert.Equal(
                version["setup"]!["dataProtectionKeys"]!.GetValue<bool>(),
                startupValues.Contains("ALTINN_KEYS_DIRECTORY")
            );
        }
    }

    [Fact]
    public void RuntimeDirectory_HasSubdirectoriesAndFilesOfDistinctNames()
    {
        JsonObject directory = _contract["runtimeDirectory"]!.AsObject();
        string[] subdirectories = [.. directory.Select(d => d.Value!["name"]!.GetValue<string>())];
        Assert.Equal(subdirectories.Distinct(StringComparer.Ordinal), subdirectories);

        foreach (KeyValuePair<string, JsonNode?> subdirectory in directory)
        {
            string[] files = [.. subdirectory.Value!["files"]!.AsArray().Select(f => f!["name"]!.GetValue<string>())];
            Assert.Equal(files.Distinct(StringComparer.Ordinal), files);
            Assert.All(files, f => Assert.EndsWith(".json", f, StringComparison.Ordinal));
        }
    }

    [Fact]
    public void RuntimeConfigurationFiles_AreListedInTheOrderTheyLoad()
    {
        foreach (string subdirectory in new[] { "runtimeConfiguration", "appSecrets" })
        {
            string[] files =
            [
                .. _contract["runtimeDirectory"]![subdirectory]!["files"]!
                    .AsArray()
                    .Select(f => f!["name"]!.GetValue<string>()),
            ];

            Assert.Equal(files.Order(StringComparer.Ordinal), files);
        }
    }

    [Fact]
    public void ConfigurationOrder_EndsWithAppSecretsThenRuntimeConfiguration()
    {
        string[] sources =
        [
            .. _contract["configurationOrder"]!.AsArray().Select(s => s!["source"]!.GetValue<string>()),
        ];

        Assert.Equal(sources.Distinct(StringComparer.Ordinal), sources);
        Assert.Equal(["appSecrets", "runtimeConfiguration"], sources[^2..]);
    }

    [Fact]
    public void Load_ReadsTheEmbeddedContract()
    {
        AppContractFile contract = AppContractFile.Load();

        Assert.Equal(
            _contract["imageLabels"]!["runtimeVersion"]!["name"]!.GetValue<string>(),
            contract.RuntimeVersionLabel
        );
        Assert.Equal(
            _contract["imageLabels"]!["altinnAppVersion"]!["name"]!.GetValue<string>(),
            contract.AltinnAppVersionLabel
        );
        Assert.Equal(RuntimeVersions().Count(), contract.RuntimeVersions.Count);
    }

    private static IEnumerable<JsonNode> RuntimeVersions() => _contract["runtimeVersions"]!.AsArray().Select(v => v!);

    private static string[] Strings(JsonNode? array) => [.. array!.AsArray().Select(s => s!.GetValue<string>())];

    private static IEnumerable<string> Errors(EvaluationResults results) =>
        results
            .Details.Where(d => d.Errors is not null)
            .SelectMany(d => d.Errors!.Select(e => $"{d.InstanceLocation}: {e.Value}"));
}

/// <summary>The contract's files in <c>src/common/app-contract</c>, which the build copies next to the tests.</summary>
internal static class ContractFiles
{
    public static string Directory { get; } = Path.Join(AppContext.BaseDirectory, "contract");

    public static string Read(string name) => File.ReadAllText(Path.Join(Directory, name));
}
