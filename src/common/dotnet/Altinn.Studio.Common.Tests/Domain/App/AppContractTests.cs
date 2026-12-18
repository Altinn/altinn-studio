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
          "imageLabels": {
            "runtimeVersion": "a", "formsAppLibraryVersion": "b", "appSpec": "c",
            "formsAppPackaging": "d", "formsAppBaseImage": "e", "formsAppBaseImageLine": "f", "formsAppBaseImageRevision": "g"
          },
          "formsApp": { "runtimeVersions": [ { "runtimeVersion": 9, "libraryVersions": { "from": "9.0.0-0", "before": "10.0.0-0" } } ] }
        }
        """;

    private const string Setup = """
        {
          "ports": [ { "name": "http", "port": 5005 } ],
          "routes": [ { "path": "/{org}/{app}/", "port": "http" } ],
          "health": {
            "startup": { "port": "http", "path": "/s" },
            "readiness": { "port": "http", "path": "/r" },
            "liveness": { "port": "http", "path": "/l" }
          },
          "startupValues": [ STARTUP ],
          "runtimeDirectory": {
            "runtimeConfiguration": { "name": "runtime-config", "files": [] },
            "appSecrets": { "name": "app-secrets", "files": [] },
            "provisionedSecrets": { "name": "provisioned-secrets", "files": [ { "name": "app-codes.json" } ] }
          },
          "runtimeConfiguration": {
            "C:D": { "required": "always", "appliesWhileRunning": false, "deployed": "common", "localRun": true }
          },
          "formsApp": {
            "configurationOrder": [ "appSettings", "runtimeConfiguration" ],
            "provisionedSecrets": { "app-codes.json": { "section": "AppCodes" } },
            "features": { "eFormidling": { "onlyIn": [ "tt02", "production" ] } },
            "runtimeConfiguration": {
              "A:B": { "required": { "feature": "eFormidling" }, "appliesWhileRunning": true, "deployed": "environment", "localRun": false }
            }
          }
        }
        """;

    [Fact]
    public void Contract_ReadsTheContractFiles()
    {
        AppContract contract = TestContract.Value;

        Assert.Equal(
            new ImageLabels(
                "studio.altinn.app-runtime.version",
                "studio.altinn.forms-app.library.version",
                "studio.altinn.app.spec",
                "studio.altinn.forms-app.packaging",
                "studio.altinn.forms-app.base-image",
                "studio.altinn.forms-app.base-image.line",
                "studio.altinn.forms-app.base-image.revision"
            ),
            contract.ImageLabels
        );
        RuntimeVersionSupport nine = Assert.Single(contract.FormsAppRuntimeVersions);
        Assert.Equal(9, nine.Version.Number);
        RuntimeVersionSetup setup = Assert.IsType<RuntimeVersionSetup>(contract.Find(nine.Version));
        Assert.Equal([new Port("http", 5005)], setup.Ports);
        Assert.Equal([new Route("/{org}/{app}/", "http")], setup.Routes);
        Assert.Equal(
            new HealthChecks(
                new HealthCheck("http", "/health/startup"),
                new HealthCheck("http", "/health/ready"),
                new HealthCheck("http", "/health/live")
            ),
            setup.Health
        );
        StartupValue resourceAttributes = setup.StartupValues.Single(v => v.Name == "OTEL_RESOURCE_ATTRIBUTES");
        StartupValueSource.Attributes attributes = Assert.IsType<StartupValueSource.Attributes>(
            resourceAttributes.Deployed
        );
        Assert.Contains(new ResourceAttributeTemplate("k8s.pod.uid", "{instanceId}"), attributes.Values);
        StartupValueSource.Attributes localAttributes = Assert.IsType<StartupValueSource.Attributes>(
            resourceAttributes.LocalRun
        );
        Assert.Contains(new ResourceAttributeTemplate("service.version", "{appVersion}"), localAttributes.Values);
        Assert.Equal(
            new StartupValue(
                "ALTINN_ENVIRONMENT",
                new StartupValueSource.Format("{environment}"),
                new StartupValueSource.Fixed("local")
            ),
            setup.StartupValues.Single(v => v.Name == "ALTINN_ENVIRONMENT")
        );
        Assert.Equal(
            new StartupValue(
                "ALTINN_APP_VERSION",
                new StartupValueSource.Format("{appVersion}"),
                new StartupValueSource.Fixed("local")
            ),
            setup.StartupValues.Single(v => v.Name == "ALTINN_APP_VERSION")
        );
        Assert.Equal(ConfigurationSource.RuntimeConfiguration, setup.FormsApp.ConfigurationOrder[^1]);
    }

    [Fact]
    public void Contract_RuntimeDirectoryHasDistinctNamesInTheOrderTheyLoad()
    {
        foreach (RuntimeVersionSetup setup in TestContract.Value.RuntimeVersions)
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
    public void Contract_ConfigurationEndsWithTheRuntimeDirectory()
    {
        foreach (RuntimeVersionSetup setup in TestContract.Value.RuntimeVersions)
        {
            Assert.Equal(
                [
                    ConfigurationSource.AppSecrets,
                    ConfigurationSource.ProvisionedServices,
                    ConfigurationSource.RuntimeConfiguration,
                ],
                setup.FormsApp.ConfigurationOrder.Skip(setup.FormsApp.ConfigurationOrder.Count - 3)
            );
        }
    }

    [Fact]
    public void Contract_RequiredKeysReachEveryRun()
    {
        foreach (RuntimeVersionSetup setup in TestContract.Value.RuntimeVersions)
        {
            Assert.All(
                AllKeys(setup).Where(k => k.Required is KeyRequirement.Always),
                k => Assert.True(k.Deployed is not null && k.LocalRun && k.UnavailableIn.Count == 0, k.Name)
            );
        }
    }

    [Fact]
    public void Contract_FeatureKeysLeaveOutOnlyWhereTheFeatureIsUnavailable()
    {
        foreach (RuntimeVersionSetup setup in TestContract.Value.RuntimeVersions)
        {
            foreach (RuntimeConfigurationKey key in setup.FormsApp.RuntimeConfiguration)
            {
                if (key.Required is KeyRequirement.ForFeature { Feature: var name })
                {
                    Feature feature = setup.FormsApp.Features.Single(f => f.Name == name);
                    Assert.True(key.LocalRun || feature.OnlyIn.Count > 0, key.Name);
                    Assert.True(key.UnavailableIn.All(e => !feature.OnlyIn.Contains(e)), key.Name);
                }
            }
        }
    }

    [Fact]
    public void Contract_NoKeyIsAStartupValueOrInBothParts()
    {
        foreach (RuntimeVersionSetup setup in TestContract.Value.RuntimeVersions)
        {
            Assert.DoesNotContain(
                AllKeys(setup),
                k => setup.StartupValues.Any(v => v.Name == k.Name.Replace(":", "__", System.StringComparison.Ordinal))
            );
            Assert.Equal(AllKeys(setup).Count(), AllKeys(setup).Select(k => k.Name).Distinct().Count());
        }
    }

    [Fact]
    public void Contract_ReadsTheKeysAndFeatures()
    {
        RuntimeVersionSetup nine = TestContract.Value.RuntimeVersions[0];

        Assert.Equal(
            ["GeneralSettings:HostName", "GeneralSettings:ExternalAppBaseUrl"],
            nine.RuntimeConfiguration.Select(k => k.Name)
        );
        Assert.Equal(33, nine.FormsApp.RuntimeConfiguration.Count);
        Assert.Equal(
            [RuntimeEnvironment.TT02, RuntimeEnvironment.Production],
            nine.FormsApp.Features.Single(f => f.Name == "eFormidling").OnlyIn
        );
        Assert.Null(
            nine.FormsApp.RuntimeConfiguration.Single(k => k.Name == "AppSettings:AppFrontendAssetBaseUrl").Deployed
        );
    }

    [Fact]
    public void Find_GivesNothingForARuntimeVersionTheContractDoesNotKnow()
    {
        Assert.True(RuntimeVersion.TryCreate(10, out RuntimeVersion ten));

        Assert.Null(TestContract.Value.Find(ten));
    }

    [Fact]
    public void Parse_ReadsAValidContract()
    {
        AppContract contract = Parse(Contract, StartupValues("""{ "name": "A", "deployed": { "value": "x" } }"""));

        Assert.Equal("c", contract.ImageLabels.AppSpec);
    }

    [Fact]
    public void Parse_ReadsAnEmptyValue()
    {
        AppContract contract = Parse(
            Contract,
            StartupValues("""{ "name": "A", "deployed": { "value": "" }, "localRun": { "value": "" } }""")
        );

        Assert.Equal(
            new StartupValue("A", new StartupValueSource.Fixed(""), new StartupValueSource.Fixed("")),
            Assert.Single(Assert.Single(contract.RuntimeVersions).StartupValues)
        );
    }

    [Theory]
    [InlineData("""{ "name": "A", "deployed": { "value": "x" }, "description": "prose" }""", "description")]
    [InlineData("""{ "name": "", "deployed": { "value": "x" } }""", "has text")]
    [InlineData("""{ "name": "A", "deployed": { "format": "" } }""", "has text")]
    [InlineData("""{ "name": "A", "deployed": { "value": "x", "format": "{app}" } }""", "Set one of")]
    [InlineData("""{ "name": "A", "deployed": { "format": "{namespace}" } }""", "placeholder")]
    [InlineData(
        """{ "name": "A", "deployed": { "value": "x" }, "localRun": { "format": "{environment}" } }""",
        "local run"
    )]
    [InlineData(
        """{ "name": "A", "deployed": { "value": "x" }, "localRun": { "format": "{instanceId}" } }""",
        "local run"
    )]
    [InlineData("""{ "name": "A", "deployed": { "fieldRef": "metadata.uid" } }""", "fieldRef")]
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
    [InlineData("\"appSpec\": \"c\"", "\"appSpec\": \"c\", \"appSpec\": \"d\"", "Duplicate key 'appSpec' (line 3, ")]
    [InlineData(
        "\"formsAppBaseImageRevision\": \"g\"",
        "\"formsAppBaseImageRevision\": \"g\",",
        "Trailing comma is not allowed (line 4, "
    )]
    [InlineData("\"runtimeVersion\": 9", "\"runtimeVersion\": 09", "Invalid number (line 6, ")]
    [InlineData("\"from\": \"9.0.0-0\"", "\"from\": \"9.0.0-0\" // first", "Expected comma or end of object (line 6, ")]
    public void Parse_RefusesAContractThatIsNotJson(string from, string to, string error)
    {
        string contract = Contract.Replace(from, to, System.StringComparison.Ordinal);
        Assert.NotEqual(Contract, contract);

        InvalidDataException exception = Assert.Throws<InvalidDataException>(() =>
            Parse(contract, StartupValues("""{ "name": "A", "deployed": { "value": "x" } }"""))
        );

        Assert.StartsWith(
            "app-contract.json is not JSON: " + error,
            exception.Message,
            System.StringComparison.Ordinal
        );
    }

    [Fact]
    public void Parse_RefusesARuntimeVersionFileThatIsNotJson()
    {
        string setup = StartupValues("""{ "name": "A", "name": "B", "deployed": { "value": "x" } }""");

        InvalidDataException exception = Assert.Throws<InvalidDataException>(() => Parse(Contract, setup));

        Assert.StartsWith(
            "runtime-versions/9.json is not JSON: Duplicate key 'name'",
            exception.Message,
            System.StringComparison.Ordinal
        );
    }

    [Theory]
    [InlineData("\"appSpec\": \"c\"", "\"appSpec\": \"a\"")]
    [InlineData("\"formsAppBaseImageRevision\": \"g\"", "\"formsAppBaseImageRevision\": \"e\"")]
    public void Parse_RefusesTwoImageLabelsWithTheSameName(string label, string sameName)
    {
        string contract = Contract.Replace(label, sameName, System.StringComparison.Ordinal);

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
    public void Parse_RefusesASectionForAFileTheRuntimeDirectoryDoesNotHave()
    {
        string setup = StartupValues("""{ "name": "A", "deployed": { "value": "x" } }""")
            .Replace("\"app-codes.json\": {", "\"other.json\": {", System.StringComparison.Ordinal);

        InvalidDataException exception = Assert.Throws<InvalidDataException>(() => Parse(Contract, setup));

        Assert.Contains("other.json", exception.Message, System.StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(
        "\"path\": \"/{org}/{app}/\", \"port\": \"http\"",
        "\"path\": \"/{org}/{app}/\", \"port\": \"web\"",
        "No port"
    )]
    [InlineData("\"startup\": { \"port\": \"http\"", "\"startup\": { \"port\": \"web\"", "No port")]
    [InlineData(
        "{ \"name\": \"http\", \"port\": 5005 }",
        "{ \"name\": \"http\", \"port\": 5005 }, { \"name\": \"http\", \"port\": 5006 }",
        "twice"
    )]
    [InlineData(
        "{ \"name\": \"http\", \"port\": 5005 }",
        "{ \"name\": \"http\", \"port\": 5005 }, { \"name\": \"metrics\", \"port\": 5005 }",
        "twice"
    )]
    [InlineData(
        "{ \"name\": \"http\", \"port\": 5005 }",
        "{ \"name\": \"Http\", \"port\": 5005 }",
        "not a port's name"
    )]
    [InlineData("\"path\": \"/r\"", "\"path\": \"r\"", "does not start with /")]
    public void Parse_RefusesPortsRoutesAndHealthChecksThatDoNotFit(string from, string to, string error)
    {
        string setup = StartupValues("""{ "name": "A", "deployed": { "value": "x" } }""")
            .Replace(from, to, System.StringComparison.Ordinal);

        InvalidDataException exception = Assert.Throws<InvalidDataException>(() => Parse(Contract, setup));

        Assert.Contains(error, exception.Message, System.StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("{ \"feature\": \"events\" }", "not one of the forms app library's features")]
    [InlineData("\"sometimes\"", "not always")]
    public void Parse_RefusesARequirementTheStartupCheckCannotApply(string required, string error)
    {
        string setup = StartupValues("""{ "name": "A", "deployed": { "value": "x" } }""")
            .Replace("""{ "feature": "eFormidling" }""", required, System.StringComparison.Ordinal);

        InvalidDataException exception = Assert.Throws<InvalidDataException>(() => Parse(Contract, setup));

        Assert.Contains(error, exception.Message, System.StringComparison.Ordinal);
    }

    [Fact]
    public void Parse_RefusesAKeyEveryAppGetsThatDependsOnAFeature()
    {
        string setup = StartupValues("""{ "name": "A", "deployed": { "value": "x" } }""")
            .Replace(
                "\"C:D\": { \"required\": \"always\",",
                "\"C:D\": { \"required\": { \"feature\": \"eFormidling\" },",
                System.StringComparison.Ordinal
            );

        InvalidDataException exception = Assert.Throws<InvalidDataException>(() => Parse(Contract, setup));

        Assert.Contains("features", exception.Message, System.StringComparison.Ordinal);
    }

    [Fact]
    public void Parse_RefusesARangeForARuntimeVersionWithoutAFile()
    {
        Assert.Throws<InvalidDataException>(() => AppContract.Parse(Contract, new Dictionary<string, string>()));
    }

    [Fact]
    public void Parse_RefusesAContractThatGivesTheLibraryNoRuntimeVersion()
    {
        string contract = Contract.Replace(
            """{ "runtimeVersion": 9, "libraryVersions": { "from": "9.0.0-0", "before": "10.0.0-0" } }""",
            string.Empty,
            System.StringComparison.Ordinal
        );
        string setup = StartupValues("""{ "name": "A", "deployed": { "value": "x" } }""");

        InvalidDataException exception = Assert.Throws<InvalidDataException>(() =>
            AppContract.Parse(contract, new Dictionary<string, string> { ["9.json"] = setup })
        );

        Assert.Contains("no runtime version", exception.Message, System.StringComparison.Ordinal);
    }

    // Only the .NET reader refuses these. Go decides nothing from the range, so it reads only that both are versions.
    [Theory]
    [InlineData("9.0.0-rc.1", "9.0.0-rc.1")]
    [InlineData("9.0.0-rc.1", "9.0.0-RC.1")]
    [InlineData("9.0.0-rc.1", "9.0.0-rc.1+other")]
    [InlineData("9.0.0-rc.1", "8.11.0")]
    public void Parse_RefusesARangeThatDoesNotStartBeforeItEnds(string from, string before)
    {
        string contract = Contract.Replace(
            """{ "from": "9.0.0-0", "before": "10.0.0-0" }""",
            $$"""{ "from": "{{from}}", "before": "{{before}}" }""",
            System.StringComparison.Ordinal
        );
        string setup = StartupValues("""{ "name": "A", "deployed": { "value": "x" } }""");

        InvalidDataException exception = Assert.Throws<InvalidDataException>(() =>
            AppContract.Parse(contract, new Dictionary<string, string> { ["9.json"] = setup })
        );

        Assert.Contains("not before", exception.Message, System.StringComparison.Ordinal);
    }

    // The second pair overlaps only for experimental packages, whose versions start at 10.0.0-0.
    [Theory]
    [InlineData("11.0.0-0", "10.0.0-0")]
    [InlineData("10.0.0", "10.0.0-rc.1")]
    public void Parse_RefusesOverlappingRanges(string nineBefore, string tenFrom)
    {
        InvalidDataException exception = Assert.Throws<InvalidDataException>(() =>
            ParseNineAndTen(nineBefore, tenFrom)
        );

        Assert.Contains("overlapping", exception.Message, System.StringComparison.Ordinal);
    }

    [Fact]
    public void Parse_ReadsRangesThatMeetAtTheFirstPrerelease()
    {
        AppContract contract = ParseNineAndTen("10.0.0-0", "10.0.0-rc.1");

        Assert.Equal(2, contract.FormsAppRuntimeVersions.Count);
    }

    private static AppContract ParseNineAndTen(string nineBefore, string tenFrom)
    {
        string contract = Contract.Replace(
            """{ "runtimeVersion": 9, "libraryVersions": { "from": "9.0.0-0", "before": "10.0.0-0" } }""",
            $$"""
            { "runtimeVersion": 9, "libraryVersions": { "from": "9.0.0-0", "before": "{{nineBefore}}" } },
            { "runtimeVersion": 10, "libraryVersions": { "from": "{{tenFrom}}", "before": "12.0.0-0" } }
            """,
            System.StringComparison.Ordinal
        );
        string setup = StartupValues("""{ "name": "A", "deployed": { "value": "x" } }""");
        return AppContract.Parse(contract, new Dictionary<string, string> { ["9.json"] = setup, ["10.json"] = setup });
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

    private static IEnumerable<RuntimeConfigurationKey> AllKeys(RuntimeVersionSetup setup) =>
        setup.RuntimeConfiguration.Concat(setup.FormsApp.RuntimeConfiguration);
}
