using System.Collections.Generic;
using System.IO;
using System.Linq;
using Altinn.Studio.Common.Domain;
using Altinn.Studio.Common.Domain.App;
using Xunit;

namespace Altinn.Studio.Common.Tests.Domain.App;

// Altinn.Studio.Common has an Assert of its own, which the enclosing namespace would find first.
using Assert = Xunit.Assert;

public sealed class AppContractTests
{
    private const string Contract = """
        {
          "imageLabels": { "runtimeVersion": "a", "altinnAppVersion": "b", "appSpec": "c" },
          "formApp": { "runtimeVersions": [ { "runtimeVersion": 9, "altinnAppVersions": { "from": "9.0.0-0", "before": "10.0.0-0" } } ] }
        }
        """;

    private const string Setup = """
        {
          "pod": { "port": 5005, "basePath": "/{org}/{app}/", "probes": { "startup": "/s", "readiness": "/r", "liveness": "/l" } },
          "startupValues": [ STARTUP ],
          "runtimeDirectory": {
            "runtimeConfiguration": { "name": "runtime-config", "files": [] },
            "appSecrets": { "name": "app-secrets", "files": [] },
            "provisionedSecrets": { "name": "provisioned-secrets", "files": [] }
          },
          "configurationOrder": [ "appSettings", "runtimeConfiguration" ],
          "features": { "eFormidling": { "onlyIn": [ "tt02", "production" ] } },
          "runtimeConfiguration": {
            "A:B": { "required": { "feature": "eFormidling" }, "readBy": "altinnAppLibraries", "appliesWhileRunning": true, "deployed": "environment", "localRun": false }
          }
        }
        """;

    [Fact]
    public void Embedded_ReadsTheContractFiles()
    {
        AppContract contract = AppContract.Embedded;

        Assert.Equal(
            new ImageLabels(
                "studio.altinn.app-runtime.version",
                "studio.altinn.altinn-app.version",
                "studio.altinn.app.spec"
            ),
            contract.ImageLabels
        );
        RuntimeVersionSupport nine = Assert.Single(contract.FormAppRuntimeVersions);
        Assert.Equal(9, nine.Version.Number);
        RuntimeVersionSetup setup = Assert.IsType<RuntimeVersionSetup>(contract.Find(nine.Version));
        Assert.Equal(5005, setup.Pod.Port);
        Assert.Equal(
            new StartupValueSource.FieldRef("metadata.uid"),
            setup.StartupValues.Single(v => v.Name == "POD_UID").Deployed
        );
        Assert.Equal(ConfigurationSource.RuntimeConfiguration, setup.ConfigurationOrder[^1]);
    }

    [Fact]
    public void Embedded_RuntimeDirectoryHasDistinctNamesInTheOrderTheyLoad()
    {
        foreach (RuntimeVersionSetup setup in AppContract.Embedded.RuntimeVersions)
        {
            RuntimeDirectory directory = setup.RuntimeDirectory;
            RuntimeSubdirectory[] subdirectories =
            [
                directory.RuntimeConfiguration,
                directory.AppSecrets,
                directory.ProvisionedSecrets,
            ];
            Assert.Equal(subdirectories.Length, subdirectories.Select(s => s.Name).Distinct().Count());
            Assert.All(
                subdirectories.SelectMany(s => s.Files),
                f => Assert.EndsWith(".json", f.Name, System.StringComparison.Ordinal)
            );
            foreach (RuntimeSubdirectory loaded in new[] { directory.RuntimeConfiguration, directory.AppSecrets })
            {
                string[] names = [.. loaded.Files.Select(f => f.Name)];
                Assert.Equal(names.Order(System.StringComparer.Ordinal), names);
            }
        }
    }

    [Fact]
    public void Embedded_ConfigurationEndsWithTheRuntimeDirectory()
    {
        foreach (RuntimeVersionSetup setup in AppContract.Embedded.RuntimeVersions)
        {
            Assert.Equal(
                [ConfigurationSource.AppSecrets, ConfigurationSource.RuntimeConfiguration],
                setup.ConfigurationOrder.Skip(setup.ConfigurationOrder.Count - 2)
            );
        }
    }

    [Fact]
    public void Embedded_RequiredKeysReachEveryRun()
    {
        foreach (RuntimeVersionSetup setup in AppContract.Embedded.RuntimeVersions)
        {
            Assert.All(
                setup.RuntimeConfiguration.Where(k => k.Required is KeyRequirement.Always),
                k => Assert.True(k.Deployed is not null && k.LocalRun && k.UnavailableIn.Count == 0, k.Name)
            );
        }
    }

    [Fact]
    public void Embedded_FeatureKeysLeaveOutOnlyWhereTheFeatureIsUnavailable()
    {
        foreach (RuntimeVersionSetup setup in AppContract.Embedded.RuntimeVersions)
        {
            foreach (RuntimeConfigurationKey key in setup.RuntimeConfiguration)
            {
                if (key.Required is KeyRequirement.ForFeature { Feature: var name })
                {
                    Feature feature = setup.Features.Single(f => f.Name == name);
                    Assert.True(key.LocalRun || feature.OnlyIn.Count > 0, key.Name);
                    Assert.True(key.UnavailableIn.All(e => !feature.OnlyIn.Contains(e)), key.Name);
                }
            }
        }
    }

    [Fact]
    public void Embedded_NoKeyIsAStartupValue()
    {
        foreach (RuntimeVersionSetup setup in AppContract.Embedded.RuntimeVersions)
        {
            Assert.DoesNotContain(
                setup.RuntimeConfiguration,
                k => setup.StartupValues.Any(v => v.Name == k.Name.Replace(":", "__", System.StringComparison.Ordinal))
            );
        }
    }

    [Fact]
    public void Embedded_ReadsTheKeysAndFeatures()
    {
        RuntimeVersionSetup nine = AppContract.Embedded.RuntimeVersions[0];

        Assert.Equal(35, nine.RuntimeConfiguration.Count);
        Assert.Equal(
            [RuntimeEnvironment.TT02, RuntimeEnvironment.Production],
            nine.Features.Single(f => f.Name == "eFormidling").OnlyIn
        );
        Assert.Null(nine.RuntimeConfiguration.Single(k => k.Name == "AppSettings:AppFrontendAssetBaseUrl").Deployed);
    }

    [Fact]
    public void Find_GivesNothingForARuntimeVersionTheContractDoesNotKnow()
    {
        Assert.True(RuntimeVersion.TryCreate(10, out RuntimeVersion ten));

        Assert.Null(AppContract.Embedded.Find(ten));
    }

    [Fact]
    public void Parse_ReadsAValidContract()
    {
        AppContract contract = Parse(Contract, StartupValues("""{ "name": "A", "deployed": { "value": "x" } }"""));

        Assert.Equal("c", contract.ImageLabels.AppSpec);
    }

    [Theory]
    [InlineData("""{ "name": "A", "deployed": { "value": "x" }, "description": "prose" }""", "description")]
    [InlineData("""{ "name": "A", "deployed": { "value": "x", "format": "{app}" } }""", "Set one of")]
    [InlineData("""{ "name": "A", "deployed": { "format": "{namespace}" } }""", "placeholder")]
    [InlineData(
        """{ "name": "A", "deployed": { "format": "$(B)" } }, { "name": "B", "deployed": { "value": "x" } }""",
        "has not set before it"
    )]
    [InlineData(
        """{ "name": "A", "deployed": { "value": "x" }, "localRun": { "fieldRef": "metadata.uid" } }""",
        "fieldRef"
    )]
    [InlineData("""{ "name": "A", "deployed": { "studioctl": { "optional": true } } }""", "studioctl")]
    [InlineData(
        """{ "name": "A", "deployed": { "value": "x" } }, { "name": "A", "deployed": { "value": "y" } }""",
        "twice"
    )]
    [InlineData(
        """{ "name": "A", "deployed": { "byEnvironment": { "values": { "prod": "P" }, "otherwise": "S" } } }""",
        "prod"
    )]
    public void Parse_RefusesAStartupValueTheRuntimeCouldNotGive(string startupValues, string error)
    {
        InvalidDataException exception = Assert.Throws<InvalidDataException>(() =>
            Parse(Contract, StartupValues(startupValues))
        );

        Assert.Contains(error, exception.Message, System.StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("{ \"feature\": \"events\" }", "not one of the features")]
    [InlineData("\"sometimes\"", "not always")]
    public void Parse_RefusesARequirementTheStartupCheckCannotApply(string required, string error)
    {
        string setup = StartupValues("""{ "name": "A", "deployed": { "value": "x" } }""")
            .Replace("""{ "feature": "eFormidling" }""", required, System.StringComparison.Ordinal);

        InvalidDataException exception = Assert.Throws<InvalidDataException>(() => Parse(Contract, setup));

        Assert.Contains(error, exception.Message, System.StringComparison.Ordinal);
    }

    [Fact]
    public void Parse_RefusesTwoImageLabelsWithTheSameName()
    {
        string contract = Contract.Replace("\"appSpec\": \"c\"", "\"appSpec\": \"a\"", System.StringComparison.Ordinal);

        Assert.Throws<InvalidDataException>(() =>
            Parse(contract, StartupValues("""{ "name": "A", "deployed": { "value": "x" } }"""))
        );
    }

    [Theory]
    [InlineData("0")]
    [InlineData("65536")]
    public void Parse_RefusesAPortOutsideTheTcpRange(string port)
    {
        string setup = StartupValues("""{ "name": "A", "deployed": { "value": "x" } }""")
            .Replace("\"port\": 5005", $"\"port\": {port}", System.StringComparison.Ordinal);

        Assert.Throws<InvalidDataException>(() => Parse(Contract, setup));
    }

    [Theory]
    [InlineData("appSettings, runtimeConfiguration")]
    [InlineData("1")]
    public void Parse_RefusesAConfigurationSourceThatIsNotTheNameOfOne(string source)
    {
        string setup = StartupValues("""{ "name": "A", "deployed": { "value": "x" } }""")
            .Replace("\"appSettings\", \"runtimeConfiguration\"", $"\"{source}\"", System.StringComparison.Ordinal);

        Assert.Throws<InvalidDataException>(() => Parse(Contract, setup));
    }

    [Fact]
    public void Parse_RefusesAKeyThatIsThereTwice()
    {
        string setup = StartupValues("""{ "name": "A", "deployed": { "value": "x" } }""")
            .Replace("\"port\": 5005", "\"port\": 5005, \"port\": 5006", System.StringComparison.Ordinal);

        Assert.Throws<InvalidDataException>(() => Parse(Contract, setup));
    }

    [Fact]
    public void Parse_RefusesARangeForARuntimeVersionWithoutAFile()
    {
        Assert.Throws<InvalidDataException>(() => AppContract.Parse(Contract, new Dictionary<string, string>()));
    }

    [Fact]
    public void Parse_RefusesOverlappingRanges()
    {
        string contract = Contract.Replace(
            """{ "runtimeVersion": 9, "altinnAppVersions": { "from": "9.0.0-0", "before": "10.0.0-0" } }""",
            """
            { "runtimeVersion": 9, "altinnAppVersions": { "from": "9.0.0-0", "before": "11.0.0-0" } },
            { "runtimeVersion": 10, "altinnAppVersions": { "from": "10.0.0-0", "before": "12.0.0-0" } }
            """,
            System.StringComparison.Ordinal
        );
        string setup = StartupValues("""{ "name": "A", "deployed": { "value": "x" } }""");

        InvalidDataException exception = Assert.Throws<InvalidDataException>(() =>
            AppContract.Parse(contract, new Dictionary<string, string> { ["9.json"] = setup, ["10.json"] = setup })
        );

        Assert.Contains("overlapping", exception.Message, System.StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("v9.json")]
    [InlineData("8.json")]
    [InlineData("9.yaml")]
    public void Parse_RefusesAFileNotNamedForARuntimeVersion(string name)
    {
        string setup = StartupValues("""{ "name": "A", "deployed": { "value": "x" } }""");

        Assert.Throws<InvalidDataException>(() =>
            AppContract.Parse(Contract, new Dictionary<string, string> { ["9.json"] = setup, [name] = setup })
        );
    }

    private static AppContract Parse(string contract, string setup) =>
        AppContract.Parse(contract, new Dictionary<string, string> { ["9.json"] = setup });

    private static string StartupValues(string values) =>
        Setup.Replace("STARTUP", values, System.StringComparison.Ordinal);
}
