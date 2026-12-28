using Altinn.Studio.Cli.Upgrade;
using Altinn.Studio.Cli.Upgrade.V8ToV9;
using Altinn.Studio.Common.AppTesting;

namespace Studioctl.Tests.Upgrade;

public sealed class TelemetrySettingsTests
{
    private const string Id = "app.telemetrySettings";
    private const string Settings = "App/appsettings.json";
    private const string Production = "App/appsettings.Production.json";

    private static Task<UpgradeRun> Run(TestApp app) => UpgradeRun.Of(app, new TelemetrySettings());

    private static (string Code, int Line, string Symbol)[] Findings(UpgradeRun run) =>
        [
            .. run.Step(Id)
                .Findings.Select(finding =>
                    (finding.Code, Assert.Single(finding.Evidence).Line, Assert.Single(finding.Evidence).Symbol)
                ),
        ];

    [Fact]
    public async Task RemovesTheSettingsOfTheTemplateAndLeavesTheRestAsWritten()
    {
        var app = TestApp
            .Empty()
            .WithFile(
                Settings,
                """
                {
                  "AppSettings": {
                    "RuntimeCookieName": "AltinnStudioRuntime",
                    "UseOpenTelemetry": true
                  },
                  // Platform
                  "PlatformSettings": {
                    "SubscriptionKey": "retrieved from environment at runtime"
                  },
                  "ApplicationInsights": {
                    "InstrumentationKey": "retrieved from environment at runtime"
                  }
                }
                """
            );

        var run = await Run(app);

        Assert.Equal(
            """
            {
              "AppSettings": {
                "RuntimeCookieName": "AltinnStudioRuntime"
              },
              // Platform
              "PlatformSettings": {
                "SubscriptionKey": "retrieved from environment at runtime"
              }
            }
            """,
            run.Text(Settings)
        );
        var step = run.Step(Id);
        Assert.Equal(StepStatus.Completed, step.Status);
        Assert.All(step.Findings, finding => Assert.Equal(FindingKind.Changed, finding.Kind));
        Assert.Equal(
            [("settings.removed", 4, "AppSettings:UseOpenTelemetry"), ("settings.removed", 10, "ApplicationInsights")],
            Findings(run)
        );
        Assert.Equal(
            "Removed AppSettings:UseOpenTelemetry from App/appsettings.json: every v9 app exports its telemetry with OpenTelemetry.",
            step.Findings[0].Message
        );
        Assert.StartsWith(
            "Removed the ApplicationInsights section from App/appsettings.json: v9 apps export telemetry only over OpenTelemetry, to the runtime's collectors",
            step.Findings[1].Message,
            StringComparison.Ordinal
        );
    }

    [Theory]
    [InlineData("false")]
    [InlineData("\"no\"")]
    [InlineData("null")]
    public async Task AnAppThatDidNotHaveOpenTelemetryOnIsToldItNowHas(string value)
    {
        var app = TestApp
            .Empty()
            .WithFile(
                Settings,
                "{\"AppSettings\":{\"UseOpenTelemetry\":" + value + ",\"UseOpenTelemetryCollector\":true,\"Kept\":1}}"
            );

        var run = await Run(app);

        Assert.Equal("""{"AppSettings":{"Kept":1}}""", run.Text(Settings));
        Assert.Equal(
            [
                ("settings.review", "AppSettings:UseOpenTelemetry"),
                ("settings.removed", "AppSettings:UseOpenTelemetryCollector"),
            ],
            Findings(run).Select(finding => (finding.Code, finding.Symbol))
        );
        Assert.Contains(
            "which did not have it on: v9 apps export telemetry only over OpenTelemetry",
            run.Step(Id).Findings[0].Message,
            StringComparison.Ordinal
        );
    }

    [Fact]
    public async Task ASectionThatHeldAKeyOfItsOwnIsRemovedAndAPersonIsToldItIsNotRead()
    {
        var app = TestApp
            .Empty()
            .WithFile(
                Settings,
                """
                {
                  "applicationInsights": { // the key
                    "ConnectionString": "InstrumentationKey=00000000-0000-0000-0000-000000000000", /* old */
                    "InstrumentationKey": "retrieved from environment at runtime"
                  },
                  "A": 1
                }
                """
            );

        var run = await Run(app);

        Assert.Equal(
            """
            {
              "A": 1
            }
            """,
            run.Text(Settings)
        );
        var finding = Assert.Single(run.Step(Id).Findings);
        Assert.Equal(("settings.review", FindingKind.Changed), (finding.Code, finding.Kind));
        Assert.True(finding.NeedsReview);
        Assert.Contains("connection string it held is not read", finding.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("00000000", finding.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task RemovesTheLoggerSettingsAndNamesTheLevelTheyHad()
    {
        var app = TestApp
            .Empty()
            .WithFile(
                Settings,
                """
                {
                  "Logging": {
                    "LogLevel": {
                      "Default": "Warning"
                    },
                    "ApplicationInsights": {
                      "LogLevel": {
                        "Default": "Information",
                        "Microsoft": "Warning"
                      }
                    }
                  },
                  "MyIntegration": {
                    "ApplicationInsights": { "Key": "kept" }
                  }
                }
                """
            );

        var run = await Run(app);

        Assert.Equal(
            """
            {
              "Logging": {
                "LogLevel": {
                  "Default": "Warning"
                }
              },
              "MyIntegration": {
                "ApplicationInsights": { "Key": "kept" }
              }
            }
            """,
            run.Text(Settings)
        );
        var finding = Assert.Single(run.Step(Id).Findings);
        Assert.Equal(("settings.review", 6, "Logging:ApplicationInsights"), Findings(run)[0]);
        Assert.StartsWith(
            "Removed Logging:ApplicationInsights from App/appsettings.json (Default was Information): v9 has no Application Insights logger provider.",
            finding.Message,
            StringComparison.Ordinal
        );
    }

    [Fact]
    public async Task RemovesTheOpenTelemetrySettingsAtTheRootWithoutSayingWhatTheyHeld()
    {
        var app = TestApp
            .Empty()
            .WithFile(
                Settings,
                """
                {
                  "AppSettings": {
                    "OTEL_SERVICE_NAME": "nested keys are not the SDK's"
                  },
                  "OTEL_RESOURCE_ATTRIBUTES": "deployment.environment=Local",
                  "otel_exporter_otlp_headers": "api-key=secret",
                  "OpenTelemetry": {
                    "ElasticExporter": { "Endpoint": "https://elastic.example" }
                  }
                }
                """
            )
            .WithFile(Production, """{"OTEL_RESOURCE_ATTRIBUTES":"deployment.environment=Production"}""");

        var run = await Run(app);

        Assert.Equal(
            """
            {
              "AppSettings": {
                "OTEL_SERVICE_NAME": "nested keys are not the SDK's"
              },
              "OpenTelemetry": {
                "ElasticExporter": { "Endpoint": "https://elastic.example" }
              }
            }
            """,
            run.Text(Settings)
        );
        Assert.Equal("{}", run.Text(Production));
        Assert.Equal(
            [
                ("settings.review", 1, "OTEL_RESOURCE_ATTRIBUTES"),
                ("settings.review", 5, "OTEL_RESOURCE_ATTRIBUTES"),
                ("settings.review", 6, "otel_exporter_otlp_headers"),
            ],
            Findings(run).OrderBy(finding => finding.Line)
        );
        Assert.All(
            run.Step(Id).Findings,
            finding =>
            {
                Assert.DoesNotContain("secret", finding.Message, StringComparison.Ordinal);
                Assert.DoesNotContain("deployment.environment=", finding.Message, StringComparison.Ordinal);
                Assert.Contains("override the file", finding.Message, StringComparison.Ordinal);
            }
        );
    }

    [Fact]
    public async Task RemovesASectionWrittenFlattenedAndKeepsTheByteOrderMarkAndLineEndings()
    {
        byte[] bom = System.Text.Encoding.UTF8.GetPreamble();
        var app = TestApp
            .Empty()
            .WithFile(
                Production,
                [
                    .. bom,
                    .. "{\r\n  \"A\": 1, // a\r\n  \"ApplicationInsights:InstrumentationKey\": \"x\",\r\n  \"AppSettings\": { \"UseOpenTelemetryCollector\": true }\r\n}\r\n"u8,
                ]
            );

        var run = await Run(app);

        Assert.Equal([.. bom, .. "{\r\n  \"A\": 1, // a\r\n  \"AppSettings\": { }\r\n}\r\n"u8], run.Bytes(Production));
        Assert.Equal(
            [
                ("settings.removed", 4, "AppSettings:UseOpenTelemetryCollector"),
                ("settings.review", 0, "ApplicationInsights"),
            ],
            Findings(run)
        );
    }

    [Fact]
    public async Task HasNothingToSayAboutFilesWithoutTheSettings()
    {
        const string settings = """{"AppSettings":{"UseOpenTelemetryLater":true},"Logging":{"Console":{}},"OTEL":1}""";

        var run = await Run(TestApp.Empty().WithFile(Settings, settings));

        Assert.Equal(settings, run.Text(Settings));
        Assert.Empty(run.Step(Id).Findings);
        Assert.Empty((await Run(TestApp.Empty())).Step(Id).Findings);
    }

    [Fact]
    public async Task AFileThatGivesAKeyTwoValuesIsLeftToAPerson()
    {
        const string twice = """
            {
              "ApplicationInsights": { "InstrumentationKey": "a" },
              "applicationinsights": { "InstrumentationKey": "b" }
            }
            """;

        var run = await Run(TestApp.Empty().WithFile(Settings, twice));

        Assert.Equal(twice, run.Text(Settings));
        Assert.Equal("file.unreadablePart", Assert.Single(run.Step("app.read").Findings).Code);
        Assert.Equal(StepStatus.Blocked, run.Step(Id).Status);
    }
}
