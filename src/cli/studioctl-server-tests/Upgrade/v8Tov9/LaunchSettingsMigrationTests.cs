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

    private async Task<MigrationResult> Plan() =>
        await LaunchSettingsMigration.Plan(
            _app.Root,
            Path.Combine(_app.Root, AppPaths.Project),
            TestContext.Current.CancellationToken
        );

    private async Task<bool> Migrate()
    {
        var plan = await Plan();
        UpgradeWorkspace.ApplyDirect(plan.Edits);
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
        UpgradeWorkspace.ApplyDirect(first.Edits);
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

    private void AssertLaunchSettings(string expected)
    {
        var actual = JsonNode.Parse(_app.Read(LaunchSettingsPath));
        Assert.True(
            JsonNode.DeepEquals(JsonNode.Parse(expected), actual),
            $"Unexpected launch settings:{Environment.NewLine}{actual}"
        );
    }
}
