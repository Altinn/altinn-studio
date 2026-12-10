using System.Text.Json.Nodes;
using Altinn.Studio.Cli.Upgrade.v8Tov9;
using Altinn.Studio.Common.Domain.App;

namespace Studioctl.Tests.Upgrade.v8Tov9;

public sealed class RuntimeConfigurationKeysMigrationTests : IDisposable
{
    private readonly TempAppFolder _app = new();

    public void Dispose() => _app.Dispose();

    private Task<MigrationResult> Migrate() =>
        RuntimeConfigurationKeysMigration.Migrate(Path.Combine(_app.Root, "App"));

    private Task<MigrationResult> Migrate(IReadOnlyList<string> keys) =>
        RuntimeConfigurationKeysMigration.Migrate(Path.Combine(_app.Root, "App"), keys);

    private static readonly string[] KestrelUrl = ["Kestrel:EndPoints:Http:Url"];

    private static string Resource(System.Reflection.Assembly assembly, string name)
    {
        using Stream stream =
            assembly.GetManifestResourceStream(name) ?? throw new InvalidOperationException($"No resource {name}.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    [Fact]
    public async Task Removes_the_keys_the_contract_names_and_keeps_the_rest_of_the_file()
    {
        _app.Write(
            "appsettings.json",
            """
            {
              // Local development
              "AppSettings": {
                "OpenIdWellKnownEndpoint": "http://localhost:5101/authentication/api/v1/openid/",
                "RuntimeCookieName": "AltinnStudioRuntime",
                "RegisterEventsWithEventsComponent": false
              },
              "GeneralSettings": {
                "SoftValidationPrefix": "*WARNING*",
                "AltinnPartyCookieName": "AltinnPartyId"
              },
              "PlatformSettings": {
                "ApiStorageEndpoint": "http://localhost:5101/storage/api/v1/",
                "SubscriptionKey": "retrieved from environment at runtime"
              },
              "EFormidlingClientSettings": {
                "BaseUrl": "http://localhost:9093/api/"
              }
            }
            """
        );

        var result = await Migrate();

        Assert.False(result.RequiresManualFollowUp);
        Assert.Equal(
            """
            {
              // Local development
              "AppSettings": {
                "RegisterEventsWithEventsComponent": false
              },
              "GeneralSettings": {
                "SoftValidationPrefix": "*WARNING*"
              },
              "PlatformSettings": {
                "SubscriptionKey": "retrieved from environment at runtime"
              }
            }
            """,
            _app.Read("appsettings.json")
        );
        // The values v8 gave the app are not the app's own, apart from the eFormidling URL, which v8 never set.
        Assert.Equal(
            [
                "appsettings.json had values of its own for EFormidlingClientSettings:BaseUrl. The runtime's values "
                    + "replace them, so check that the app does not depend on them.",
            ],
            result.Warnings
        );
    }

    [Fact]
    public async Task Removes_the_address_Kestrel_listens_on_and_the_sections_it_leaves_empty()
    {
        _app.Write(
            "appsettings.json",
            """
            {
              "Kestrel": {
                "EndPoints": {
                  "Http": {
                    "Url": "http://*:5005"
                  }
                }
              },
              "AppSettings": {
                "RegisterEventsWithEventsComponent": false
              }
            }
            """
        );

        var result = await Migrate(KestrelUrl);

        Assert.Empty(result.Warnings);
        Assert.Equal(
            """
            {
              "AppSettings": {
                "RegisterEventsWithEventsComponent": false
              }
            }
            """,
            _app.Read("appsettings.json")
        );
    }

    [Fact]
    public async Task Names_a_file_where_Kestrel_listened_elsewhere_and_keeps_its_other_endpoints()
    {
        _app.Write(
            "appsettings.json",
            """
            {
              "Kestrel": {
                "EndPoints": {
                  "Http": {
                    "Url": "http://*:0"
                  },
                  "Admin": {
                    "Url": "http://*:5006"
                  }
                }
              }
            }
            """
        );

        var result = await Migrate(KestrelUrl);

        Assert.Equal(
            [
                "appsettings.json had values of its own for Kestrel:EndPoints:Http:Url. The runtime's values replace "
                    + "them, so check that the app does not depend on them.",
            ],
            result.Warnings
        );
        Assert.Equal(
            """
            {
              "Kestrel": {
                "EndPoints": {
                  "Admin": {
                    "Url": "http://*:5006"
                  }
                }
              }
            }
            """,
            _app.Read("appsettings.json")
        );
    }

    [Fact]
    public void Takes_the_key_of_each_startup_value_that_names_one()
    {
        var assembly = typeof(RuntimeConfigurationKeysMigration).Assembly;
        JsonObject setup = JsonNode.Parse(Resource(assembly, "runtime-versions/9.json"))?.AsObject() ?? [];
        setup["startupValues"]
            ?.AsArray()
            .Add(JsonNode.Parse("""{ "name": "Section__Key", "deployed": { "value": "x" } }"""));
        AppContract contract = AppContract.Parse(
            Resource(assembly, "app-contract.json"),
            new Dictionary<string, string> { ["9.json"] = setup.ToJsonString() }
        );

        IReadOnlyList<string> keys = RuntimeConfigurationKeysMigration.KeysOf(contract);

        Assert.Contains("Section:Key", keys);
        Assert.Contains("GeneralSettings:HostName", keys);
        Assert.DoesNotContain(keys, key => key.StartsWith("OTEL", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Names_each_file_with_values_of_its_own()
    {
        _app.Write(
            "appsettings.Development.json",
            """
            {
              "GeneralSettings": {
                "HostName": "altinn3local.no"
              },
              "PlatformSettings": {
                "ApiAuthenticationEndpoint": "https://platform.tt02.altinn.no/authentication/api/v1/"
              }
            }
            """
        );
        _app.Write(
            "appsettings.json",
            """
            {
              "GeneralSettings": {
                "HostName": "local.altinn.cloud"
              }
            }
            """
        );

        var result = await Migrate();

        var warning = Assert.Single(result.Warnings);
        Assert.StartsWith(
            "appsettings.Development.json had values of its own for GeneralSettings:HostName, "
                + "PlatformSettings:ApiAuthenticationEndpoint.",
            warning,
            StringComparison.Ordinal
        );
    }

    [Fact]
    public async Task Removes_the_last_property_and_the_comma_before_it()
    {
        _app.Write(
            "appsettings.Development.json",
            "{\r\n  \"generalSettings\": {\r\n    \"A\": 1, // a\r\n    // the host\r\n    \"hostname\": \"local.altinn.cloud\" // old localtest\r\n  }\r\n}\r\n"
        );

        var result = await Migrate();

        Assert.False(result.RequiresManualFollowUp);
        Assert.Equal(
            "{\r\n  \"generalSettings\": {\r\n    \"A\": 1 // a\r\n    // the host\r\n  }\r\n}\r\n",
            _app.Read("appsettings.Development.json")
        );
    }

    [Fact]
    public async Task Leaves_a_key_sharing_its_line_with_a_to_do()
    {
        const string content = """{ "GeneralSettings": { "HostName": "altinn3local.no", "A": 1 } }""";
        _app.Write("appsettings.json", content);

        var result = await Migrate();

        Assert.Equal(
            [
                "Remove GeneralSettings:HostName from appsettings.json: the runtime and studioctl supply them, but "
                    + "they could not be removed automatically.",
            ],
            result.Todos
        );
        Assert.Equal(content, _app.Read("appsettings.json"));
    }

    [Fact]
    public async Task Leaves_keys_with_the_same_names_in_other_sections_alone()
    {
        const string content = """
            {
              "MyIntegration": {
                "HostName": "example.com",
                "ApiStorageEndpoint": "https://example.com/"
              },
              "GeneralSettings": { "SoftValidationPrefix": "*WARNING*" }
            }
            """;
        _app.Write("appsettings.json", content);
        _app.Write("appsettings.Staging.json", "not json");
        _app.Write("appsettings.Test.json", """{ "AppSettings": { "A": 1 }, "AppSettings": { "A": 2 } }""");

        Assert.Empty((await Migrate()).Messages);
        Assert.Equal(content, _app.Read("appsettings.json"));
    }

    [Fact]
    public async Task Skips_a_file_that_is_not_utf8()
    {
        byte[] content = [.. "{ \"GeneralSettings\": { \"HostName\": \""u8, 0xFF, .. "\" } }"u8];
        _app.WriteBytes("appsettings.json", content);

        Assert.Empty((await Migrate()).Messages);
        Assert.Equal(content, _app.ReadBytes("appsettings.json"));
    }
}
