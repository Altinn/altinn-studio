using Altinn.Studio.Cli.UpgradeV2;
using Altinn.Studio.Cli.UpgradeV2.V8ToV9;
using Altinn.Studio.Common.AppTesting;
using Altinn.Studio.Common.Domain.App;

namespace Studioctl.Tests.UpgradeV2;

public sealed class LaunchSettingsTests
{
    private const string Id = "app.launchSettings";
    private const string Path = AppPaths.App + "/" + AppPaths.LaunchSettingsInProject;

    private static Task<UpgradeRun> Run(string? settings) =>
        UpgradeRun.Of(
            settings is null ? TestApp.Empty() : TestApp.Empty().WithFile(Path, settings),
            new LaunchSettings()
        );

    private static IEnumerable<(string, int, string)> Findings(UpgradeRun run) =>
        run.Step(Id).Findings.Select(finding => (finding.Code, finding.Evidence[0].Line, finding.Evidence[0].Symbol));

    [Fact]
    public async Task TheProfilesOfTheV8TemplateBecomeTheOneOfTheV9Template()
    {
        var run = await Run(
            """
            {
              "iisSettings": {
                "windowsAuthentication": false,
                "anonymousAuthentication": true,
                "iisExpress": {
                  "applicationUrl": "http://localhost:5005/",
                  "sslPort": 0
                }
              },
              "profiles": {
                "IIS Express": {
                  "commandName": "IISExpress",
                  "launchBrowser": true,
                  "environmentVariables": {
                    "ASPNETCORE_ENVIRONMENT": "Development"
                  }
                },
                "AppRef": {
                  "commandName": "Project",
                  "launchBrowser": true,
                  "environmentVariables": {
                    "ASPNETCORE_ENVIRONMENT": "Development"
                  },
                  "applicationUrl": "http://localhost:5005"
                }
              }
            }
            """
        );

        Assert.Equal(
            """
            {
              "profiles": {
                "App": {
                  "commandName": "Project",
                  "launchBrowser": true,
                  "environmentVariables": {
                    "ASPNETCORE_ENVIRONMENT": "Development"
                  },
                  "dotnetRunMessages": true
                }
              }
            }
            """,
            run.Text(Path)
        );
        var step = run.Step(Id);
        Assert.Equal(StepStatus.Completed, step.Status);
        Assert.Equal([AppPath.Parse(Path)], step.ChangedFiles);
        Assert.All(step.Findings, finding => Assert.Equal(FindingKind.Changed, finding.Kind));
        Assert.Equal(
            [
                ("launch.iisSettings", 0, ""),
                ("launch.iisProfile", 11, "IIS Express"),
                ("launch.renamedProfile", 18, "AppRef"),
                ("launch.applicationUrl", 18, "AppRef"),
                ("launch.dotnetRunMessages", 18, "AppRef"),
            ],
            Findings(run)
        );
    }

    [Fact]
    public async Task TheAppProfileLosesItsApplicationUrlAndTheV8ProfileBesideIt()
    {
        var run = await Run(
            """
            {
              "profiles": {
                "App": {
                  "commandName": "Project",
                  "dotnetRunMessages": false,
                  "applicationUrl": "http://local.altinn.cloud:8000",
                  "launchBrowser": false
                },
                "AppRef": {
                  "commandName": "Project"
                },
                "WSL": {
                  "commandName": "WSL2",
                  "applicationUrl": "http://localhost:5005"
                }
              }
            }
            """
        );

        Assert.Equal(
            """
            {
              "profiles": {
                "App": {
                  "commandName": "Project",
                  "dotnetRunMessages": false,
                  "launchBrowser": false
                },
                "WSL": {
                  "commandName": "WSL2",
                  "applicationUrl": "http://localhost:5005"
                }
              }
            }
            """,
            run.Text(Path)
        );
        Assert.Equal([("launch.legacyProfile", 9, "AppRef"), ("launch.applicationUrl", 3, "App")], Findings(run));
    }

    [Fact]
    public async Task AnAppWithoutLaunchSettingsGetsTheOnesOfTheV9Template()
    {
        var run = await Run(null);

        Assert.Equal(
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

            """.ReplaceLineEndings("\n"),
            run.Text(Path)
        );
        Assert.Equal([("launch.created", 0, "")], Findings(run));
        Assert.Equal([AppPath.Parse(Path)], run.Step(Id).ChangedFiles);
    }

    [Fact]
    public async Task AProfileIsAddedBesideTheOnesTheAppHas()
    {
        var run = await Run(
            "{\r\n  \"profiles\": {\r\n    \"Local\": { \"commandName\": \"Project\" }\r\n  }\r\n}\r\n"
        );

        Assert.Equal(
            "{\r\n  \"profiles\": {\r\n    \"Local\": { \"commandName\": \"Project\" },\r\n    \"App\": {\r\n      \"commandName\": \"Project\",\r\n      \"dotnetRunMessages\": true,\r\n      \"launchBrowser\": false,\r\n      \"environmentVariables\": {\r\n        \"ASPNETCORE_ENVIRONMENT\": \"Development\"\r\n      }\r\n    }\r\n  }\r\n}\r\n",
            run.Text(Path)
        );
        Assert.Equal([("launch.addedProfile", 0, "")], Findings(run));
    }

    [Fact]
    public async Task AnUpgradedFileIsLeftAsItIs()
    {
        const string settings = """
            {
              // Started by studioctl.
              "profiles": {
                "app": { "commandName": "Project", "dotnetRunMessages": true },
              },
            }
            """;

        var run = await Run(settings);

        Assert.Equal(settings, run.Text(Path));
        Assert.Equal(StepStatus.Completed, run.Step(Id).Status);
        Assert.Empty(run.Step(Id).Findings);
        Assert.Empty(run.Step(Id).ChangedFiles);
    }

    [Fact]
    public async Task ProfilesThatDotnetRunCannotChooseBetweenAreLeftToAPerson()
    {
        const string settings = """
            {
              "profiles": {
                "App": { "commandName": "Project" },
                "app": { "commandName": "Project" }
              }
            }
            """;

        var run = await Run(settings);

        Assert.Equal(settings, run.Text(Path));
        var step = run.Step(Id);
        Assert.Equal(StepStatus.Manual, step.Status);
        var finding = Assert.Single(step.Findings);
        Assert.Equal("launch.ambiguousProfile", finding.Code);
        Assert.Equal(["App", "app"], finding.Evidence.Select(evidence => evidence.Symbol));
    }

    [Fact]
    public async Task AnAppProfileThatDoesNotParseIsLeftAsItIs()
    {
        const string settings = """
            {
              "profiles": {
                "App": { "commandName": "Project", "dotnetRunMessages": "yes", "applicationUrl": "http://localhost" },
                "AppRef": { "commandName": "Project" }
              }
            }
            """;

        var run = await Run(settings);

        Assert.Equal(settings, run.Text(Path));
        Assert.Empty(run.Step(Id).Findings);
    }

    [Theory]
    [InlineData("[", "file.unreadable")]
    [InlineData("[]", "file.unreadable")]
    [InlineData("""{"profiles":[]}""", "file.unreadablePart")]
    public async Task AFileThatCannotBeReadBlocksTheMigration(string settings, string code)
    {
        var run = await Run(settings);

        Assert.Equal(code, Assert.Single(run.Step("app.read").Findings).Code);
        Assert.Equal(StepStatus.Blocked, run.Step(Id).Status);
        Assert.Equal(settings, run.Text(Path));
    }
}
