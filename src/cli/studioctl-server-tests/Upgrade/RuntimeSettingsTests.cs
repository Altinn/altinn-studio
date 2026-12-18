using Altinn.Studio.Cli.Upgrade;
using Altinn.Studio.Cli.Upgrade.V8ToV9;
using Altinn.Studio.Common.AppTesting;

namespace Studioctl.Tests.Upgrade;

public sealed class RuntimeSettingsTests
{
    private const string Id = "app.runtimeSettings";
    private const string Settings = "App/appsettings.json";
    private const string Development = "App/appsettings.Development.json";

    [Fact]
    public async Task RemovesTheSettingsAndKeepsTheRestOfTheFile()
    {
        var app = TestApp
            .Empty()
            .WithFile(
                Settings,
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

        var run = await UpgradeRun.Of(app, new RuntimeSettings());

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
            run.Text(Settings)
        );
        var step = run.Step(Id);
        Assert.Equal(StepStatus.Completed, step.Status);
        // The values v8 gave the app are not the app's own, apart from the eFormidling URL, which v8 never set.
        Assert.Collection(
            step.Findings,
            removed =>
            {
                Assert.Equal(("runtimeSettings.removed", FindingKind.Changed), (removed.Code, removed.Kind));
                Assert.Equal(
                    "Removed AppSettings:OpenIdWellKnownEndpoint, AppSettings:RuntimeCookieName, "
                        + "GeneralSettings:AltinnPartyCookieName, PlatformSettings:ApiStorageEndpoint from "
                        + "App/appsettings.json: the runtime supplies them, and studioctl for a local run.",
                    removed.Message
                );
                Assert.Equal([4, 5, 10, 13], removed.Evidence.Select(where => where.Line));
            },
            review =>
            {
                Assert.Equal(("runtimeSettings.review", FindingKind.Changed), (review.Code, review.Kind));
                Assert.True(review.NeedsReview);
                Assert.Equal(
                    "Removed EFormidlingClientSettings:BaseUrl from App/appsettings.json, which gave them values of "
                        + "its own. The runtime's values replace them, so check that the app does not depend on them. "
                        + "A local run does not have eFormidling.",
                    review.Message
                );
                var where = Assert.Single(review.Evidence);
                Assert.Equal(
                    (Settings, 17, "EFormidlingClientSettings:BaseUrl"),
                    (where.Path.Value, where.Line, where.Symbol)
                );
            }
        );
    }

    [Fact]
    public async Task SaysStudioctlSuppliesOnlyTheKeysThatALocalRunHas()
    {
        var app = TestApp
            .Empty()
            .WithFile(
                Settings,
                """
                {
                  "AppSettings": {
                    "EFormidlingSender": "910075918",
                    "RuntimeCookieName": "AltinnStudioRuntime"
                  },
                  "PlatformFrontendSettings": {
                    "BrokerApiBaseUrl": "https://broker.example.com/"
                  },
                  "EFormidlingClientSettings": {
                    "BaseUrl": [1]
                  }
                }
                """
            );

        var run = await UpgradeRun.Of(app, new RuntimeSettings());

        Assert.Equal(
            [
                (
                    "runtimeSettings.removed",
                    "Removed AppSettings:EFormidlingSender from App/appsettings.json: the runtime supplies them where "
                        + "it supplies eFormidling, and a local run does not have eFormidling."
                ),
                (
                    "runtimeSettings.removed",
                    "Removed AppSettings:RuntimeCookieName from App/appsettings.json: the runtime supplies them, and "
                        + "studioctl for a local run."
                ),
                (
                    "runtimeSettings.review",
                    "Removed PlatformFrontendSettings:BrokerApiBaseUrl from App/appsettings.json, which gave them "
                        + "values of its own. The runtime's values replace them, so check that the app does not depend "
                        + "on them. A local run does not have brokerFileTransfer."
                ),
                (
                    "runtimeSettings.remove",
                    "Remove EFormidlingClientSettings:BaseUrl from App/appsettings.json: the runtime supplies them "
                        + "where it supplies eFormidling, and a local run does not have eFormidling, but they could not "
                        + "be removed automatically."
                ),
            ],
            run.Step(Id).Findings.Select(finding => (finding.Code, finding.Message))
        );
    }

    [Fact]
    public async Task NamesEachFileWithValuesOfItsOwnAndDoesNotDiscloseThem()
    {
        var app = TestApp
            .Empty()
            .WithFile(
                Development,
                """
                {
                  "generalSettings": {
                    "hostname": "altinn3local.no"
                  },
                  "PlatformSettings:ApiAuthenticationEndpoint": "https://platform.tt02.altinn.no/authentication/api/v1/"
                }
                """
            )
            .WithFile(Settings, """{"GeneralSettings":{"HostName":"local.altinn.cloud"}}""");

        var run = await UpgradeRun.Of(app, new RuntimeSettings());

        Assert.Equal("{\n}", run.Text(Development));
        Assert.Equal("{}", run.Text(Settings));
        Assert.Equal(
            [("runtimeSettings.review", Development), ("runtimeSettings.removed", Settings)],
            run.Step(Id).Findings.Select(finding => (finding.Code, finding.Evidence[0].Path.Value))
        );
        var review = run.Step(Id).Findings[0];
        Assert.Equal(
            ["GeneralSettings:HostName", "PlatformSettings:ApiAuthenticationEndpoint"],
            review.Evidence.Select(where => where.Symbol)
        );
        Assert.DoesNotContain("altinn3local", review.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("tt02", review.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task RemovesTheAddressKestrelListensOnAndTheSectionsThatLeavesEmpty()
    {
        var app = TestApp
            .Empty()
            .WithFile(
                Settings,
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

        var run = await UpgradeRun.Of(app, new RuntimeSettings());

        Assert.Equal(
            """
            {
              "AppSettings": {
                "RegisterEventsWithEventsComponent": false
              }
            }
            """,
            run.Text(Settings)
        );
        var removed = Assert.Single(run.Step(Id).Findings);
        Assert.Equal("runtimeSettings.removed", removed.Code);
        Assert.Equal("Kestrel:EndPoints:Http:Url", Assert.Single(removed.Evidence).Symbol);
    }

    [Fact]
    public async Task NamesAFileWhereKestrelListenedElsewhereAndKeepsItsOtherEndpoints()
    {
        var app = TestApp
            .Empty()
            .WithFile(
                Settings,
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

        var run = await UpgradeRun.Of(app, new RuntimeSettings());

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
            run.Text(Settings)
        );
        var review = Assert.Single(run.Step(Id).Findings);
        Assert.Equal("runtimeSettings.review", review.Code);
        Assert.Equal("Kestrel:EndPoints:Http:Url", Assert.Single(review.Evidence).Symbol);
    }

    [Fact]
    public async Task KeepsASectionThatHadNothingInItBefore()
    {
        const string settings = """{"Kestrel":{},"GeneralSettings":{"HostName":"local.altinn.cloud","Empty":{}}}""";

        var run = await UpgradeRun.Of(TestApp.Empty().WithFile(Settings, settings), new RuntimeSettings());

        Assert.Equal("""{"Kestrel":{},"GeneralSettings":{"Empty":{}}}""", run.Text(Settings));
    }

    [Fact]
    public async Task RemovesASectionThatTheObsoleteSettingsAndTheseLeaveEmptyTogether()
    {
        var app = TestApp
            .Empty()
            .WithFile(
                Settings,
                """{"AppSettings":{"EnforceDataTypeTaskId":true,"RuntimeCookieName":"AltinnStudioRuntime"},"Other":1}"""
            );

        var run = await UpgradeRun.Of(app, new ObsoleteSettings(), new RuntimeSettings());

        Assert.Equal("""{"Other":1}""", run.Text(Settings));
    }

    [Fact]
    public async Task RemovesTheLastPropertyWithTheCommaBeforeItAndKeepsTheComments()
    {
        const string before =
            "{\r\n  \"generalSettings\": {\r\n    \"A\": 1, // a\r\n    // the host\r\n    \"hostname\": \"local.altinn.cloud\" // old localtest\r\n  }\r\n}\r\n";

        var run = await UpgradeRun.Of(TestApp.Empty().WithFile(Development, before), new RuntimeSettings());

        Assert.Equal(
            "{\r\n  \"generalSettings\": {\r\n    \"A\": 1 // a\r\n    // the host\r\n    // old localtest\r\n  }\r\n}\r\n",
            run.Text(Development)
        );
    }

    [Fact]
    public async Task RemovesASettingThatSharesItsLineWithOthers()
    {
        var app = TestApp
            .Empty()
            .WithFile(Settings, """{ "GeneralSettings": { "HostName": "local.altinn.cloud", "A": 1 } }""");

        var run = await UpgradeRun.Of(app, new RuntimeSettings());

        Assert.Equal("""{ "GeneralSettings": { "A": 1 } }""", run.Text(Settings));
        Assert.Equal("runtimeSettings.removed", Assert.Single(run.Step(Id).Findings).Code);
    }

    [Theory]
    [InlineData("""{"GeneralSettings":{"HostName":[1,2]}}""")]
    [InlineData("""{"generalsettings":{"hostname":{"unowned":1}}}""")]
    public async Task WarnsAboutASettingThatHoldsMoreAndStillRemovesTheOthers(string settings)
    {
        var app = TestApp
            .Empty()
            .WithFile(Settings, settings)
            .WithFile(Development, """{"GeneralSettings":{"HostName":"local.altinn.cloud"}}""");

        var run = await UpgradeRun.Of(app, new RuntimeSettings());

        Assert.Equal(settings, run.Text(Settings));
        Assert.Equal("{}", run.Text(Development));
        var warning = Assert.Single(run.Step(Id).Findings, finding => finding.Code == "runtimeSettings.remove");
        Assert.Equal(FindingKind.Warning, warning.Kind);
        Assert.Equal("GeneralSettings:HostName", Assert.Single(warning.Evidence).Symbol);
        Assert.StartsWith(
            "Remove GeneralSettings:HostName from App/appsettings.json:",
            warning.Message,
            StringComparison.Ordinal
        );
    }

    [Theory]
    [InlineData(
        """{"MyIntegration":{"HostName":"example.com","ApiStorageEndpoint":"https://example.com/"},"GeneralSettings":{"SoftValidationPrefix":"*WARNING*"}}"""
    )]
    [InlineData("""{"AppSettings":{"Hostname":"altinn3local.no"}}""")]
    [InlineData("""{}""")]
    public async Task HasNothingToSayAboutFilesWithoutTheSettings(string settings)
    {
        var run = await UpgradeRun.Of(TestApp.Empty().WithFile(Settings, settings), new RuntimeSettings());

        Assert.Equal(settings, run.Text(Settings));
        Assert.Empty(run.Step(Id).Findings);
        Assert.Empty((await UpgradeRun.Of(TestApp.Empty(), new RuntimeSettings())).Step(Id).Findings);
    }

    [Fact]
    public async Task AFileThatGivesAKeyTwoValuesIsLeftToAPerson()
    {
        const string twice = """{"GeneralSettings":{"HostName":"a"},"generalsettings":{"hostname":"b"}}""";

        var run = await UpgradeRun.Of(TestApp.Empty().WithFile(Settings, twice), new RuntimeSettings());

        Assert.Equal(twice, run.Text(Settings));
        Assert.Equal("file.unreadablePart", Assert.Single(run.Step("app.read").Findings).Code);
        Assert.Equal(StepStatus.Blocked, run.Step(Id).Status);
    }
}
