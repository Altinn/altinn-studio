using Altinn.Studio.Cli.UpgradeV2;
using Altinn.Studio.Cli.UpgradeV2.V8ToV9;
using Altinn.Studio.Common.AppTesting;
using Altinn.Studio.Common.Domain.App;

namespace Studioctl.Tests.UpgradeV2;

public sealed class ConfirmationAtProcessEndTests
{
    private const string Id = "app.onProcessEndConfirm";
    private const string Metadata = "App/config/applicationmetadata.json";
    private const string Settings = "App/appsettings.json";
    private const string Staging = "App/appsettings.Staging.json";
    private const string Program = "App/Program.cs";

    private const string WithoutOnProcessEnd = """
        {
          "id": "ttd/app",
          "org": "ttd",
          "dataTypes": []
        }
        """;

    private const string Confirming = """
        {
          "id": "ttd/app",
          "org": "ttd",
          "dataTypes": [],
          "onProcessEnd": { "confirm": true }
        }
        """;

    private static string Process(params string[] elements) =>
        "<bpmn:definitions xmlns:bpmn=\"http://www.omg.org/spec/BPMN/20100524/MODEL\" xmlns:altinn=\"http://altinn.no/process\">\n  <bpmn:process id=\"p\">\n"
        + string.Concat(elements.Select(element => "    " + element + "\n"))
        + "  </bpmn:process>\n</bpmn:definitions>\n";

    private static string Task(string id, string type, string element = "serviceTask", string configuration = "") =>
        $"<bpmn:{element} id=\"{id}\"><bpmn:extensionElements><altinn:taskExtension><altinn:taskType>{type}</altinn:taskType>{configuration}</altinn:taskExtension></bpmn:extensionElements></bpmn:{element}>";

    private static string Sending(string disabled) =>
        Task(
            "Task_Send",
            "eFormidling",
            configuration: $"<altinn:eFormidlingConfig>{disabled}</altinn:eFormidlingConfig>"
        );

    private static string Archiving => Task("Task_Fiks", "fiksArkiv");

    private static string MarkInstanceComplete(string value, string section = "FiksArkivSettings") =>
        $$"""{ "{{section}}": { "SuccessHandling": { "MarkInstanceComplete": {{value}} } } }""";

    private static TestApp App(string process, string settings = "") =>
        settings.Length == 0
            ? TestApp.Empty().WithFile(Metadata, WithoutOnProcessEnd).WithFile(AppPaths.Process, process)
            : TestApp
                .Empty()
                .WithFile(Metadata, WithoutOnProcessEnd)
                .WithFile(AppPaths.Process, process)
                .WithFile(Settings, settings);

    public static TheoryData<string, string, string> ConfirmedInV8 =>
        new()
        {
            { "an eFormidling service task", Process(Task("Task_Send", "eFormidling")), "" },
            { "an eFormidling task written as a task", Process(Task("Task_Send", "EFormidling", "task")), "" },
            {
                "an eFormidling task disabled only locally",
                Process(Sending("<altinn:disabled env=\"local\">true</altinn:disabled>")),
                ""
            },
            {
                "an eFormidling task disabled except in production",
                Process(
                    Sending(
                        "<altinn:disabled>true</altinn:disabled><altinn:disabled env=\"production\">false</altinn:disabled>"
                    )
                ),
                ""
            },
            { "a Fiks Arkiv task with MarkInstanceComplete on", Process(Archiving), MarkInstanceComplete("true") },
            {
                "a Fiks Arkiv task with MarkInstanceComplete on as a text, in camel case",
                Process(Archiving),
                """{ "fiksArkivSettings": { "successHandling": { "markInstanceComplete": "True" } } }"""
            },
        };

    [Theory]
    [MemberData(nameof(ConfirmedInV8))]
    public async Task ConfirmsAtProcessEndWhereATaskConfirmedInV8(string because, string process, string settings)
    {
        var run = await UpgradeRun.Of(App(process, settings), new ConfirmationAtProcessEnd());

        Assert.Equal(Confirming, run.Text(Metadata));
        var finding = Assert.Single(run.Step(Id).Findings);
        Assert.True(("process.enabledConfirmation", FindingKind.Changed) == (finding.Code, finding.Kind), because);
        Assert.Equal(new Evidence(AppPath.Parse(Metadata), Symbol: "onProcessEnd.confirm"), finding.Evidence[0]);
    }

    public static TheoryData<string, string, string> NotConfirmedInV8 =>
        new()
        {
            { "no eFormidling or Fiks Arkiv task", Process(Task("Task_1", "data", "task")), "" },
            {
                "a Fiks Arkiv task without MarkInstanceComplete, which is off by default",
                Process(Archiving),
                """{ "FiksArkivSettings": { "SuccessHandling": { "MoveToNextTask": true } } }"""
            },
            { "a Fiks Arkiv task with MarkInstanceComplete off", Process(Archiving), MarkInstanceComplete("false") },
            {
                "a Fiks Arkiv task with MarkInstanceComplete on in a section the code does not name",
                Process(Archiving),
                MarkInstanceComplete("true", "App-FiksArkivSettings")
            },
            {
                "MarkInstanceComplete on without a Fiks Arkiv task",
                Process(Task("Task_1", "data", "task")),
                MarkInstanceComplete("true")
            },
        };

    [Theory]
    [MemberData(nameof(NotConfirmedInV8))]
    public async Task LeavesTheMetadataWhereNothingConfirmedInV8(string because, string process, string settings)
    {
        var run = await UpgradeRun.Of(App(process, settings), new ConfirmationAtProcessEnd());

        Assert.Equal(WithoutOnProcessEnd, run.Text(Metadata));
        Assert.True(run.Step(Id).Findings.Count == 0, because);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ReadsMarkInstanceCompleteInTheSectionTheCodeNames(bool compiled)
    {
        var app = App(Process(Archiving), MarkInstanceComplete("true", "App-FiksArkivSettings"))
            .WithFile(
                Program,
                """
                using Altinn.App.Clients.Fiks.Extensions;

                internal static class Startup
                {
                    internal static void Register(IServiceCollection services) =>
                        services.AddFiksArkiv().WithFiksArkivConfig("App-FiksArkivSettings");
                }
                """
            );
        var snapshot = UpgradeRun.Snapshot(app);

        var run = await UpgradeRun.Of(
            compiled ? snapshot.Given(V8Project.Value, FiksArkivSettingsTests.V8.Value) : snapshot,
            new ConfirmationAtProcessEnd()
        );

        Assert.Equal(Confirming, run.Text(Metadata));
        var finding = Assert.Single(run.Step(Id).Findings);
        Assert.Contains("MarkInstanceComplete on in App/appsettings.json", finding.Message, StringComparison.Ordinal);
        Assert.Contains(
            new Evidence(AppPath.Parse(Settings), 1, "App-FiksArkivSettings:SuccessHandling:MarkInstanceComplete"),
            finding.Evidence
        );
    }

    [Fact]
    public async Task ASectionTheUpgradeCannotReadIsLeftToAPerson()
    {
        var app = App(Process(Archiving), MarkInstanceComplete("true", "App-FiksArkivSettings"))
            .WithFile(
                Program,
                """
                using Altinn.App.Clients.Fiks.Extensions;

                internal static class Startup
                {
                    internal static void Register(IServiceCollection services, string section) =>
                        services.AddFiksArkiv().WithFiksArkivConfig(section);
                }
                """
            );

        var run = await UpgradeRun.Of(app, new ConfirmationAtProcessEnd());

        Assert.Equal(WithoutOnProcessEnd, run.Text(Metadata));
        var finding = Assert.Single(run.Step(Id).Findings);
        Assert.Equal(("process.unknownConfirmation", FindingKind.Manual), (finding.Code, finding.Kind));
        Assert.Equal(["WithFiksArkivConfig", "Task_Fiks"], finding.Evidence.Select(evidence => evidence.Symbol));
    }

    [Fact]
    public async Task TheSettingIsReadAsItWasBeforeTheFiksArkivSettingsMigrationRemovedIt()
    {
        var app = App(Process(Archiving), MarkInstanceComplete("true"));

        var run = await UpgradeRun.Of(app, new FiksArkivSettings(), new ConfirmationAtProcessEnd());

        Assert.Equal("""{ "FiksArkivSettings": { "SuccessHandling": { } } }""", run.Text(Settings));
        Assert.Equal(Confirming, run.Text(Metadata));
        Assert.Equal("process.enabledConfirmation", Assert.Single(run.Step(Id).Findings).Code);
    }

    [Theory]
    [InlineData("eFormidling")]
    [InlineData("EFormidling")]
    public async Task AnEFormidlingTaskDisabledEverywhereConfirmedNothingAndTheFindingSaysWhatToDoWhenItIsEnabled(
        string taskType
    )
    {
        var run = await UpgradeRun.Of(
            App(
                Process(
                    Task(
                        "Task_Send",
                        taskType,
                        configuration: "<altinn:eFormidlingConfig><altinn:disabled>true</altinn:disabled></altinn:eFormidlingConfig>"
                    )
                )
            ),
            new ConfirmationAtProcessEnd()
        );

        Assert.Equal(WithoutOnProcessEnd, run.Text(Metadata));
        var finding = Assert.Single(run.Step(Id).Findings);
        Assert.Equal(("process.deliveryDisabled", FindingKind.Warning), (finding.Code, finding.Kind));
        Assert.Contains("'Task_Send' are disabled in every environment", finding.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("true", "false", "off in App/appsettings.Staging.json", Staging, Settings)]
    [InlineData(null, "true", "off in App/appsettings.json (not set, off by default)", Settings, Staging)]
    public async Task MarkInstanceCompleteOffInAnEnvironmentStillConfirmsAndSaysWhereItWasOff(
        string? inBase,
        string inStaging,
        string offWhere,
        string offFile,
        string onFile
    )
    {
        var app = App(Process(Archiving), inBase is null ? "{}" : MarkInstanceComplete(inBase))
            .WithFile(Staging, MarkInstanceComplete(inStaging));

        var run = await UpgradeRun.Of(app, new ConfirmationAtProcessEnd());

        Assert.Equal(Confirming, run.Text(Metadata));
        var findings = run.Step(Id).Findings;
        Assert.Equal(
            [
                ("process.confirmationOverrides", FindingKind.Warning),
                ("process.enabledConfirmation", FindingKind.Changed),
            ],
            findings.Select(finding => (finding.Code, finding.Kind))
        );
        Assert.Contains(offWhere, findings[0].Message, StringComparison.Ordinal);
        Assert.Equal(AppPath.Parse(offFile), Assert.Single(findings[0].Evidence).Path);
        Assert.Equal(
            [AppPath.Parse(Metadata), AppPath.Parse(AppPaths.Process), AppPath.Parse(onFile)],
            findings[1].Evidence.Select(evidence => evidence.Path)
        );
        Assert.Contains($"Fiks Arkiv task 'Task_Fiks'", findings[1].Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("true", "process.alreadyConfirms", "Checked")]
    [InlineData("false", "process.keptConfirmation", "Warning")]
    public async Task AConfirmThatIsWrittenIsLeftAsItIs(string confirm, string code, string kind)
    {
        var metadata = $$"""{ "id": "ttd/app", "OnProcessEnd": { "Confirm": {{confirm}} } }""";
        var app = TestApp
            .Empty()
            .WithFile(Metadata, metadata)
            .WithFile(AppPaths.Process, Process(Task("Task_Send", "eFormidling")));

        var run = await UpgradeRun.Of(app, new ConfirmationAtProcessEnd());

        Assert.Equal(metadata, run.Text(Metadata));
        var finding = Assert.Single(run.Step(Id).Findings);
        Assert.Equal((code, kind), (finding.Code, finding.Kind.ToString()));
        Assert.Contains("'Task_Send'", finding.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(
        """{ "id": "ttd/app", "onProcessEnd": null }""",
        """{ "id": "ttd/app", "onProcessEnd": { "confirm": true } }"""
    )]
    [InlineData("""{ "id": "ttd/app", "onProcessEnd": 5 }""", """{ "id": "ttd/app", "onProcessEnd": 5 }""")]
    public async Task AnOnProcessEndThatIsNullIsSetAndOneThatDoesNotParseIsLeft(string metadata, string expected)
    {
        var app = TestApp
            .Empty()
            .WithFile(Metadata, metadata)
            .WithFile(AppPaths.Process, Process(Task("Task_Send", "eFormidling")));

        var run = await UpgradeRun.Of(app, new ConfirmationAtProcessEnd());

        Assert.Equal(expected, run.Text(Metadata));
    }

    [Fact]
    public async Task AnAppWithoutMetadataIsToldWhatToAdd()
    {
        var app = TestApp.Empty().WithFile(AppPaths.Process, Process(Task("Task_Send", "eFormidling")));

        var run = await UpgradeRun.Of(app, new ConfirmationAtProcessEnd());

        var finding = Assert.Single(run.Step(Id).Findings);
        Assert.Equal(("process.missingConfirmationMetadata", FindingKind.Manual), (finding.Code, finding.Kind));
    }

    [Fact]
    public async Task UnreadableMetadataBlocksTheMigration()
    {
        const string malformed = """{ "id": "ttd/app" """;
        var app = TestApp
            .Empty()
            .WithFile(Metadata, malformed)
            .WithFile(AppPaths.Process, Process(Task("Task_Send", "eFormidling")));

        var run = await UpgradeRun.Of(app, new ConfirmationAtProcessEnd());

        Assert.Equal("file.unreadable", Assert.Single(run.Step("app.read").Findings).Code);
        Assert.Equal(StepStatus.Blocked, run.Step(Id).Status);
        Assert.Equal(malformed, run.Text(Metadata));
    }
}
