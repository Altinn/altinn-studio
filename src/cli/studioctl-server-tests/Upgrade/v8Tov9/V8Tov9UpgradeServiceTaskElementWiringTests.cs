using Altinn.Studio.Cli.Upgrade;
using Altinn.Studio.Cli.Upgrade.v8Tov9;
using static Studioctl.Tests.Upgrade.v8Tov9.BpmnBuilder;

namespace Studioctl.Tests.Upgrade.v8Tov9;

/// <summary>
/// Runs the whole upgrade, to show that the steps that read the process see what the steps before them changed.
/// </summary>
public sealed class V8Tov9UpgradeServiceTaskElementWiringTests : IDisposable
{
    private readonly TempAppFolder _app = new();

    public void Dispose() => _app.Dispose();

    [Fact]
    public async Task LaterProcessStepsSeeTheChangedTaskAsAServiceTask()
    {
        WriteProject();
        _app.Write(
            "config/process/process.bpmn",
            Process(
                StartEvent("Start"),
                Task("Task_1", "data"),
                Task("Task_Arkiv", "fiksArkiv"),
                Task("Task_Wait", "feedback"),
                EndEvent("End"),
                Flow("f1", "Start", "Task_1"),
                Flow("f2", "Task_1", "Task_Arkiv"),
                Flow("f3", "Task_Arkiv", "Task_Wait"),
                Flow("f4", "Task_Wait", "End")
            )
        );

        var report = await Upgrade();

        Assert.Contains(
            "'Task_Arkiv' (fiksArkiv)",
            MessagesOf(report, "Service task elements"),
            StringComparison.Ordinal
        );
        Assert.Contains(
            "ks:fiks - Fiks: a fiksArkiv service task in config/process/process.bpmn",
            MessagesOf(report, "Maskinporten settings and scopes"),
            StringComparison.Ordinal
        );
        Assert.Contains(
            "The Fiks Arkiv task 'Task_Arkiv' is not followed by an exclusive gateway",
            MessagesOf(report, "Fiks Arkiv settings"),
            StringComparison.Ordinal
        );
        Assert.Contains(
            "Removed the feedback task 'Task_Wait' after the Fiks Arkiv service task 'Task_Arkiv'",
            MessagesOf(report, "Feedback tasks after Fiks Arkiv"),
            StringComparison.Ordinal
        );
        Assert.Contains("<bpmn:serviceTask id=\"Task_Arkiv\"", _app.Read("config/process/process.bpmn"));
    }

    [Fact]
    public async Task KeepsAGatewayAfterAnEFormidlingTaskTheUpgradeInserts()
    {
        WriteProject();
        _app.Write(
            "config/process/process.bpmn",
            Process(
                StartEvent("Start"),
                Task("Task_1", "data"),
                Task("Task_2", "confirmation"),
                Gateway("Gateway_1"),
                EndEvent("End"),
                Flow("f1", "Start", "Task_1"),
                Flow("f2", "Task_1", "Task_2"),
                Flow("f3", "Task_2", "Gateway_1"),
                ConditionalFlow("f4", "Gateway_1", "Task_1", """["equals",["gatewayAction"],"reject"]"""),
                ConditionalFlow("f5", "Gateway_1", "End", """["notEquals",["gatewayAction"],"reject"]""")
            )
        );
        _app.Write(
            "config/applicationmetadata.json",
            """
            {
              "id": "ttd/myapp",
              "eFormidling": {
                "receiver": "910075918",
                "sendAfterTaskId": "Task_2",
                "process": "urn:no:difi:profile:arkivmelding:administrasjon:ver1.0",
                "standard": "urn:no:difi:arkivmelding:xsd::arkivmelding",
                "typeVersion": "2.0",
                "type": "arkivmelding",
                "securityLevel": 3,
                "dataTypes": ["model"]
              },
              "dataTypes": []
            }
            """
        );
        _app.Write("appsettings.json", """{ "AppSettings": { "EnableEFormidling": true } }""");

        // A second run sees the inserted task in the process it reads, and must tell it apart all the same.
        foreach (var _ in new[] { 1, 2 })
        {
            var report = await Upgrade();

            var process = _app.Read("config/process/process.bpmn");
            Assert.Contains("<bpmn:serviceTask id=\"EFormidlingTask_Task_2\"", process, StringComparison.Ordinal);
            Assert.Contains("id=\"Gateway_1\"", process, StringComparison.Ordinal);
            Assert.StartsWith(
                "The exclusive gateway 'Gateway_1' routes on [\"gatewayAction\"] right after the eFormidling service "
                    + "task 'EFormidlingTask_Task_2', which the upgrade inserted after 'Task_2'.",
                MessagesOf(report, "Gateways after service tasks"),
                StringComparison.Ordinal
            );
        }
    }

    private void WriteProject() =>
        _app.Write(
            "App.csproj",
            """
            <Project Sdk="Microsoft.NET.Sdk.Web">
              <ItemGroup>
                <PackageReference Include="Altinn.App.Api" Version="8.6.5" />
                <PackageReference Include="Altinn.App.Core" Version="8.6.5" />
              </ItemGroup>
            </Project>
            """
        );

    private async Task<UpgradeReport> Upgrade()
    {
        var report = new UpgradeReport();
        await V8Tov9Upgrade.RunAsync(
            new V8Tov9UpgradeOptions(
                ProjectFolder: _app.Root,
                ProjectFile: Path.Combine("App", "App.csproj"),
                TargetMajorVersion: 9,
                TargetFramework: "net10.0",
                SkipCsprojUpgrade: true,
                ConvertPackageReferences: false,
                StudioRoot: null,
                Report: report,
                Error: new StringWriter(),
                CancellationToken: TestContext.Current.CancellationToken,
                SkipSemanticAnalysis: true
            )
        );
        return report;
    }

    private static string MessagesOf(UpgradeReport report, string step) =>
        string.Join(
            Environment.NewLine,
            Assert.Single(report.Steps, s => s.Name == step).Messages.Select(message => message.Text)
        );
}
