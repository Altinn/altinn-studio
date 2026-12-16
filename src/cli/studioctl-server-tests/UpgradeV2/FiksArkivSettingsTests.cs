using Altinn.Studio.Cli.UpgradeV2;
using Altinn.Studio.Cli.UpgradeV2.V8ToV9;
using Altinn.Studio.Common.AppTesting;
using Altinn.Studio.Common.Domain.App;

namespace Studioctl.Tests.UpgradeV2;

public sealed class FiksArkivSettingsTests
{
    private const string Id = "app.fiksArkivSettings";
    private const string Settings = "App/appsettings.json";
    private const string Production = "App/appsettings.Production.json";
    private const string Program = "App/Program.cs";

    internal static readonly Lazy<CSharpProject> V8 = new(() =>
        TestProject.Referencing(
            (
                "Altinn.App.Clients.Fiks",
                """
                namespace Altinn.App.Clients.Fiks.Configuration
                {
                    public sealed class FiksArkivSettings { }

                    public interface IFiksArkivSetupBuilder
                    {
                        IFiksArkivSetupBuilder WithFiksArkivConfig(System.Action<FiksArkivSettings> configureOptions);
                        IFiksArkivSetupBuilder WithFiksArkivConfig(string configSectionPath);
                    }
                }

                namespace Altinn.App.Clients.Fiks.Extensions
                {
                    using Altinn.App.Clients.Fiks.Configuration;

                    public interface IServiceCollection { }

                    public static class ServiceCollectionExtensions
                    {
                        public static IFiksArkivSetupBuilder AddFiksArkiv(this IServiceCollection services) => null!;

                        public static IServiceCollection ConfigureFiksArkiv(
                            this IServiceCollection services,
                            string configSectionPath
                        ) => services;
                    }
                }
                """
            )
        )
    );

    // Without the project the migration has only what the files say. With it, the compiler says what a call is.
    private static Task<UpgradeRun> Run(TestApp app, bool compiled)
    {
        var snapshot = UpgradeRun.Snapshot(app);
        return UpgradeRun.Of(compiled ? snapshot.Given(V8Project.Value, V8.Value) : snapshot, new FiksArkivSettings());
    }

    private static string Registration(string call, string more = "") =>
        $$"""
            using Altinn.App.Clients.Fiks.Extensions;

            internal static class Startup
            {
                internal static void RegisterCustomAppServices(IServiceCollection services)
                {
                    {{call}};
                }
            {{more}}
            }
            """;

    private static string Section(
        string name,
        string successHandling,
        string errorHandling = "\"Action\": \"reject\""
    ) =>
        $$"""
            {
              "{{name}}": {
                "Recipient": { "Identifier": { "Value": "0301" } },
                "SuccessHandling": { {{successHandling}} },
                "ErrorHandling": { {{errorHandling}} }
              }
            }
            """;

    [Fact]
    public async Task RemovesTheSettingsFromTheDefaultSectionOfEveryFileAndLeavesTheRestAsWritten()
    {
        var app = TestApp
            .Empty()
            .WithFile(
                Settings,
                """
                {
                  // Fiks Arkiv settings
                  "FiksArkivSettings": {
                    "SuccessHandling": {
                      "MoveToNextTask": true,
                      "Action": "confirm",
                      "MarkInstanceComplete": true,
                    },
                    "ErrorHandling": {
                      "Action": "reject",
                      "MoveToNextTask": true,
                      "MarkInstanceComplete": true
                    },
                  },
                  "SomethingElse": { "SuccessHandling": { "MoveToNextTask": false } }
                }
                """
            )
            .WithFile(Production, """{"fiksArkivSettings":{"errorHandling":{"moveToNextTask":"true"}}}""");

        var run = await Run(app, compiled: false);

        Assert.Equal(
            """
            {
              // Fiks Arkiv settings
              "FiksArkivSettings": {
                "SuccessHandling": {
                  "Action": "confirm",
                },
                "ErrorHandling": {
                  "Action": "reject",
                  "MarkInstanceComplete": true
                },
              },
              "SomethingElse": { "SuccessHandling": { "MoveToNextTask": false } }
            }
            """,
            run.Text(Settings)
        );
        Assert.Equal("""{"fiksArkivSettings":{"errorHandling":{}}}""", run.Text(Production));
        var step = run.Step(Id);
        Assert.Equal(StepStatus.Completed, step.Status);
        Assert.Equal(
            [
                ("fiksArkiv.removedAutomaticTransition", "FiksArkivSettings:ErrorHandling:MoveToNextTask", 0),
                ("fiksArkiv.removedAutomaticTransition", "FiksArkivSettings:SuccessHandling:MoveToNextTask", 5),
                ("fiksArkiv.removedAutomaticTransition", "FiksArkivSettings:ErrorHandling:MoveToNextTask", 11),
                ("fiksArkiv.removedConfirmation", "FiksArkivSettings:SuccessHandling:MarkInstanceComplete", 7),
            ],
            step.Findings.Select(finding =>
                (
                    finding.Code,
                    finding.Evidence[0].Symbol,
                    finding.Evidence[0].Path == AppPath.Parse(Settings) ? finding.Evidence[0].Line : 0
                )
            )
        );
        Assert.All(step.Findings, finding => Assert.Equal(FindingKind.Changed, finding.Kind));
        Assert.Contains("onProcessEnd.confirm", step.Findings[3].Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("\"MoveToNextTask\": false", "\"Action\": \"reject\"", "fiksArkiv.reviewSuccessTransition")]
    [InlineData("\"MoveToNextTask\": \"no\"", "\"Action\": \"reject\"", "fiksArkiv.reviewSuccessTransition")]
    [InlineData("\"Action\": \"confirm\"", "\"MoveToNextTask\": false", "fiksArkiv.reviewErrorTransition")]
    public async Task ATransitionThatWasOffIsRemovedAndTheFindingSaysWhatChanges(
        string successHandling,
        string errorHandling,
        string code
    )
    {
        var app = TestApp.Empty().WithFile(Settings, Section("FiksArkivSettings", successHandling, errorHandling));

        var run = await Run(app, compiled: false);

        Assert.DoesNotContain("MoveToNextTask", run.Text(Settings), StringComparison.Ordinal);
        var finding = Assert.Single(run.Step(Id).Findings);
        Assert.Equal((code, FindingKind.Manual), (finding.Code, finding.Kind));
        Assert.Contains("(false)", finding.Message, StringComparison.Ordinal);
        Assert.Equal(StepStatus.Manual, run.Step(Id).Status);
    }

    [Fact]
    public async Task ATransitionGivenNullWasOnAsV8TookItWithoutTheSetting()
    {
        var app = TestApp
            .Empty()
            .WithFile(Settings, Section("FiksArkivSettings", "\"MoveToNextTask\": null", "\"MoveToNextTask\": null"));

        var run = await Run(app, compiled: false);

        Assert.DoesNotContain("MoveToNextTask", run.Text(Settings), StringComparison.Ordinal);
        Assert.Equal(
            ["fiksArkiv.removedAutomaticTransition", "fiksArkiv.removedAutomaticTransition"],
            run.Step(Id).Findings.Select(finding => finding.Code)
        );
    }

    [Theory]
    [InlineData("""services.AddFiksArkiv().WithFiksArkivConfig("App-Fiks")""", true)]
    [InlineData("""services.AddFiksArkiv().WithFiksArkivConfig("App-Fiks")""", false)]
    [InlineData("""services.AddFiksArkiv().WithFiksArkivConfig(configSectionPath: @"App-Fiks")""", true)]
    [InlineData("""services.AddFiksArkiv().WithFiksArkivConfig(configSectionPath: @"App-Fiks")""", false)]
    [InlineData("""ServiceCollectionExtensions.ConfigureFiksArkiv(services, "App-Fiks")""", true)]
    [InlineData("""ServiceCollectionExtensions.ConfigureFiksArkiv(services, "App-Fiks")""", false)]
    [InlineData("""services.ConfigureFiksArkiv("App-Fiks").AddFiksArkiv()""", true)]
    [InlineData("""services.ConfigureFiksArkiv("App-Fiks").AddFiksArkiv()""", false)]
    public async Task TheSettingsAreRemovedFromTheSectionTheCodeNames(string call, bool compiled)
    {
        var app = TestApp
            .Empty()
            .WithFile(Program, Registration(call))
            .WithFile(
                Settings,
                """
                {
                  "app-fiks": { "SuccessHandling": { "MarkInstanceComplete": false, "Action": "confirm" } },
                  "FiksArkivSettings": { "SuccessHandling": { "MarkInstanceComplete": true } }
                }
                """
            );

        var run = await Run(app, compiled);

        Assert.Equal(
            """
            {
              "app-fiks": { "SuccessHandling": { "Action": "confirm" } },
              "FiksArkivSettings": { "SuccessHandling": { "MarkInstanceComplete": true } }
            }
            """,
            run.Text(Settings)
        );
        var finding = Assert.Single(run.Step(Id).Findings);
        Assert.Equal("fiksArkiv.removedConfirmation", finding.Code);
        Assert.Contains("behavior is unchanged", finding.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TheOverloadThatConfiguresInCodeNamesNoSection(bool compiled)
    {
        var app = TestApp
            .Empty()
            .WithFile(Program, Registration("services.AddFiksArkiv().WithFiksArkivConfig(options => { })"))
            .WithFile(Settings, Section("FiksArkivSettings", "\"MoveToNextTask\": true"));

        var run = await Run(app, compiled);

        Assert.DoesNotContain("MoveToNextTask", run.Text(Settings), StringComparison.Ordinal);
        Assert.Equal("fiksArkiv.removedAutomaticTransition", Assert.Single(run.Step(Id).Findings).Code);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task OnlyTheCompilerKnowsASectionNamedByAConstantOfAnotherFile(bool compiled)
    {
        var app = TestApp
            .Empty()
            .WithFile(Program, Registration("services.AddFiksArkiv().WithFiksArkivConfig(Names.Fiks)"))
            .WithFile("App/Names.cs", """internal static class Names { public const string Fiks = "App-" + "Fiks"; }""")
            .WithFile(Settings, Section("App-Fiks", "\"MoveToNextTask\": true"));

        var run = await Run(app, compiled);

        var step = run.Step(Id);
        Assert.Equal(compiled ? StepStatus.Completed : StepStatus.Manual, step.Status);
        var finding = Assert.Single(step.Findings);
        if (compiled)
        {
            Assert.Equal("fiksArkiv.removedAutomaticTransition", finding.Code);
            Assert.DoesNotContain("MoveToNextTask", run.Text(Settings), StringComparison.Ordinal);
            return;
        }

        Assert.Equal(("fiksArkiv.unknownSection", FindingKind.Manual), (finding.Code, finding.Kind));
        Assert.Equal(new Evidence(AppPath.Parse(Program), 7, "WithFiksArkivConfig"), Assert.Single(finding.Evidence));
        Assert.Equal(Section("App-Fiks", "\"MoveToNextTask\": true"), run.Text(Settings));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ASectionNamedByAVariableOrTwoDifferentSectionsAreLeftToAPerson(bool compiled)
    {
        foreach (
            var call in new[]
            {
                "var name = \"App-Fiks\"; services.AddFiksArkiv().WithFiksArkivConfig(name)",
                "services.ConfigureFiksArkiv(\"One\").AddFiksArkiv().WithFiksArkivConfig(\"Two\")",
            }
        )
        {
            var settings = Section("FiksArkivSettings", "\"MoveToNextTask\": true");
            var app = TestApp.Empty().WithFile(Program, Registration(call)).WithFile(Settings, settings);

            var run = await Run(app, compiled);

            Assert.Equal(settings, run.Text(Settings));
            Assert.Equal("fiksArkiv.unknownSection", Assert.Single(run.Step(Id).Findings).Code);
        }
    }

    [Theory]
    [InlineData(true, "fiksArkiv.removedAutomaticTransition")]
    [InlineData(false, "fiksArkiv.unknownSection")]
    public async Task AMethodOfTheAppWithTheNameIsNotTakenForTheLibrarys(bool compiled, string code)
    {
        var app = TestApp
            .Empty()
            .WithFile(
                Program,
                Registration(
                    "WithFiksArkivConfig(\"Elsewhere\")",
                    "    private static void WithFiksArkivConfig(string section) { }"
                )
            )
            .WithFile(Settings, Section("FiksArkivSettings", "\"MoveToNextTask\": true"));

        var run = await Run(app, compiled);

        Assert.Equal(code, Assert.Single(run.Step(Id).Findings).Code);
    }

    private static string Process(params string[] elements) =>
        "<bpmn:definitions xmlns:bpmn=\"http://www.omg.org/spec/BPMN/20100524/MODEL\" xmlns:altinn=\"http://altinn.no/process\">\n  <bpmn:process id=\"p\">\n"
        + string.Concat(elements.Select(element => "    " + element + "\n"))
        + "  </bpmn:process>\n</bpmn:definitions>\n";

    private static string ServiceTask(string id, string type) =>
        $"<bpmn:serviceTask id=\"{id}\"><bpmn:extensionElements><altinn:taskExtension><altinn:taskType>{type}</altinn:taskType></altinn:taskExtension></bpmn:extensionElements></bpmn:serviceTask>";

    private static string Gateway(string id) => $"<bpmn:exclusiveGateway id=\"{id}\" />";

    private static string End(string id) => $"<bpmn:endEvent id=\"{id}\" />";

    private static string Flow(string source, string target) =>
        $"<bpmn:sequenceFlow id=\"{source}-{target}\" sourceRef=\"{source}\" targetRef=\"{target}\" />";

    private static async Task<UpgradeStep> RunProcess(string process)
    {
        var run = await Run(TestApp.Empty().WithFile(AppPaths.Process, process), compiled: false);
        Assert.Equal(process, run.Text(AppPaths.Process));
        return run.Step(Id);
    }

    [Theory]
    [InlineData("fiksArkiv")]
    [InlineData("FiksArkiv")]
    public async Task AFiksArkivTaskNotFollowedByAGatewayIsToBeGivenOne(string taskType)
    {
        var step = await RunProcess(Process(ServiceTask("Task_Fiks", taskType), End("End"), Flow("Task_Fiks", "End")));

        var finding = Assert.Single(step.Findings);
        Assert.Equal(("fiksArkiv.addGateway", FindingKind.Manual), (finding.Code, finding.Kind));
        Assert.Contains(
            "'Task_Fiks' is not followed by an exclusive gateway",
            finding.Message,
            StringComparison.Ordinal
        );
        Assert.Equal(
            [
                new Evidence(AppPath.Parse(AppPaths.Process), 3, "Task_Fiks"),
                new Evidence(AppPath.Parse(AppPaths.Process), Symbol: "End"),
            ],
            finding.Evidence
        );
    }

    [Fact]
    public async Task AGatewayWithOneWayOutIsToBeGivenAnother()
    {
        var step = await RunProcess(
            Process(
                ServiceTask("Task_Fiks", "fiksArkiv"),
                Gateway("Gateway_Fiks"),
                End("End"),
                Flow("Task_Fiks", "Gateway_Fiks"),
                Flow("Gateway_Fiks", "End")
            )
        );

        var finding = Assert.Single(step.Findings);
        Assert.Equal("fiksArkiv.addGatewayExit", finding.Code);
        Assert.Equal(["Task_Fiks", "Gateway_Fiks", "End"], finding.Evidence.Select(evidence => evidence.Symbol));
    }

    [Fact]
    public async Task AGatewayWithTwoWaysOutAndOtherServiceTasksWithoutOneAreClean()
    {
        var step = await RunProcess(
            Process(
                ServiceTask("Task_Fiks", "fiksArkiv"),
                Gateway("Gateway_Fiks"),
                ServiceTask("Task_Send", "eFormidling"),
                End("End"),
                Flow("Task_Fiks", "Gateway_Fiks"),
                Flow("Gateway_Fiks", "Task_Send"),
                Flow("Gateway_Fiks", "End"),
                Flow("Task_Send", "End")
            )
        );

        Assert.Empty(step.Findings);
        Assert.Equal(StepStatus.Completed, step.Status);
    }

    [Fact]
    public async Task AnAppWithoutSettingsOrWithoutRemovedSettingsIsLeftAlone()
    {
        var empty = await Run(TestApp.Empty(), compiled: false);
        Assert.Empty(empty.Step(Id).Findings);

        var clean = Section("FiksArkivSettings", "\"Action\": \"confirm\"", "\"Action\": \"reject\"");
        var withClean = await Run(TestApp.Empty().WithFile(Settings, clean), compiled: false);
        Assert.Equal(clean, withClean.Text(Settings));
        Assert.Empty(withClean.Step(Id).Findings);
    }

    [Fact]
    public async Task BracesInCommentsBeforeHandlerDoNotBreakRemovalAndBomWithCrLfStays()
    {
        const string before = """
            {
              "FiksArkivSettings": {
                // stray { brace in line comment
                /* stray } brace in
                   block comment */
                "SuccessHandling": {
                  // "MoveToNextTask": false
                  "MoveToNextTask": true
                }
              }
            }
            """;
        var crlf = before.ReplaceLineEndings("\r\n") + "\r\n";
        byte[] bom = System.Text.Encoding.UTF8.GetPreamble();
        var app = TestApp.Empty().WithFile(Settings, [.. bom, .. System.Text.Encoding.UTF8.GetBytes(crlf)]);

        var run = await Run(app, compiled: false);

        var bytes = run.Result.Find(AppPath.Parse(Settings))?.Content.Bytes.ToArray() ?? [];
        Assert.Equal(bom, bytes[..bom.Length]);
        var after = System.Text.Encoding.UTF8.GetString(bytes[bom.Length..]);
        Assert.DoesNotContain("\"MoveToNextTask\": true", after, StringComparison.Ordinal);
        Assert.Contains("// \"MoveToNextTask\": false", after, StringComparison.Ordinal);
        Assert.EndsWith("\r\n", after, StringComparison.Ordinal);
        Assert.Equal("fiksArkiv.removedAutomaticTransition", Assert.Single(run.Step(Id).Findings).Code);
    }
}
