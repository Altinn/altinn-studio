using System.Text.Json.Nodes;
using Altinn.Studio.Cli.Upgrade;
using Altinn.Studio.Cli.Upgrade.v8Tov9;
using Altinn.Studio.Common.Domain.App;

namespace Studioctl.Tests.Upgrade.v8Tov9;

public sealed class LaunchSettingsMigrationTests : IDisposable
{
    private const string LaunchSettingsPath = AppPaths.LaunchSettingsInProject;

    private readonly TempAppFolder _app = new();

    public void Dispose() => _app.Dispose();

    private Task<MigrationResult> Plan() =>
        LaunchSettingsMigration.Plan(_app.App, TestContext.Current.CancellationToken);

    private async Task<bool> Migrate()
    {
        var plan = await Plan();
        _app.Apply(plan);
        return plan.Edits.Count > 0;
    }

    [Theory]
    [InlineData("[", "Could not parse")]
    [InlineData("[]", "does not contain a JSON object")]
    public async Task Reports_why_invalid_settings_were_replaced_only_on_the_first_run(string input, string reason)
    {
        _app.Write(LaunchSettingsPath, input);
        var first = await Plan();
        Assert.Equal(input, _app.Read(LaunchSettingsPath));
        _app.Apply(first);
        var second = await Plan();

        Assert.Contains(reason, Assert.Single(first.Warnings), StringComparison.Ordinal);
        Assert.Equal("launch.current", Assert.Single(second.Findings).Code);
        Assert.Empty(second.Edits);
    }

    [Fact]
    public async Task Removes_the_application_url_from_the_app_profile()
    {
        _app.Write(
            LaunchSettingsPath,
            """
            {
              "profiles": {
                "App": {
                  "commandName": "Project",
                  "dotnetRunMessages": true,
                  "launchBrowser": false,
                  "applicationUrl": "http://local.altinn.cloud:8000",
                  "environmentVariables": {
                    "ASPNETCORE_ENVIRONMENT": "Development"
                  }
                }
              }
            }
            """
        );

        Assert.True(await Migrate());
        AssertLaunchSettings(
            """
            {
              "profiles": {
                "App": {
                  "commandName": "Project",
                  "dotnetRunMessages": true,
                  "launchBrowser": false,
                  "environmentVariables": {
                    "ASPNETCORE_ENVIRONMENT": "Development"
                  }
                }
              }
            }
            """
        );
        Assert.False(await Migrate());
    }

    [Fact]
    public async Task Renames_a_v8_AppRef_profile_without_its_application_url()
    {
        _app.Write(
            LaunchSettingsPath,
            """
            {
              "iisSettings": {
                "windowsAuthentication": false,
                "anonymousAuthentication": true
              },
              "profiles": {
                "IIS Express": {
                  "commandName": "IISExpress"
                },
                "AppRef": {
                  "commandName": "Project",
                  "launchBrowser": false,
                  "applicationUrl": "http://localhost:5005",
                  "environmentVariables": {
                    "ASPNETCORE_ENVIRONMENT": "Development"
                  }
                }
              }
            }
            """
        );

        Assert.True(await Migrate());
        AssertLaunchSettings(
            """
            {
              "profiles": {
                "App": {
                  "commandName": "Project",
                  "launchBrowser": false,
                  "environmentVariables": {
                    "ASPNETCORE_ENVIRONMENT": "Development"
                  },
                  "dotnetRunMessages": true
                }
              }
            }
            """
        );
    }

    [Fact]
    public async Task Preserves_bom_and_crlf_and_emits_lf_when_creating_new_settings()
    {
        var crlfWithBom = TextContent
            .From(
                "{\r\n  \"profiles\": {\r\n    \"App\": {\r\n      \"commandName\": \"Project\",\r\n      \"applicationUrl\": \"http://localhost:5005\",\r\n      \"dotnetRunMessages\": true\r\n    }\r\n  }\r\n}\r\n",
                hasBom: true
            )
            .Encode();
        _app.WriteBytes(LaunchSettingsPath, crlfWithBom);

        Assert.True(await Migrate());
        var updated = _app.ReadBytes(LaunchSettingsPath);
        Assert.True(updated.AsSpan().StartsWith(System.Text.Encoding.UTF8.Preamble));
        Assert.True(TextContent.TryDecode(updated, out var text));
        Assert.Equal(ObservedLineEnding.CrLf, text.LineEndings);
        Assert.False(await Migrate());

        using var fresh = new TempAppFolder();
        var created = await LaunchSettingsMigration.Plan(fresh.App, TestContext.Current.CancellationToken);
        fresh.Apply(created);
        var freshBytes = fresh.ReadBytes(LaunchSettingsPath);
        Assert.False(freshBytes.AsSpan().StartsWith(System.Text.Encoding.UTF8.Preamble));
        Assert.True(TextContent.TryDecode(freshBytes, out var freshText));
        Assert.Equal(ObservedLineEnding.Lf, freshText.LineEndings);
        Assert.True(freshText.HasTrailingNewline);
    }

    private void AssertLaunchSettings(string expected)
    {
        var actual = JsonNode.Parse(_app.Read(LaunchSettingsPath));
        Assert.True(
            JsonNode.DeepEquals(JsonNode.Parse(expected), actual),
            $"Unexpected launch settings:{Environment.NewLine}{actual}"
        );
    }
}
