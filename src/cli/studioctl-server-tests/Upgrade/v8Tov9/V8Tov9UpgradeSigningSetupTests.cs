using Altinn.Studio.Cli.Upgrade;
using Altinn.Studio.Cli.Upgrade.v8Tov9;
using static Studioctl.Tests.Upgrade.v8Tov9.BpmnBuilder;
using static Studioctl.Tests.Upgrade.v8Tov9.PolicyXmlBuilder;

namespace Studioctl.Tests.Upgrade.v8Tov9;

/// <summary>
/// Runs the whole upgrade on a v8 app with a signing task, to show that the signing step reads the data types
/// as the taskIds and allowedContributors steps leave them.
/// </summary>
public sealed class V8Tov9UpgradeSigningSetupTests : IDisposable
{
    private readonly TempAppFolder _app = new();

    public void Dispose() => _app.Dispose();

    [Fact]
    public async Task SigningStepSeesTheTaskIdsAndContributorsOfTheEarlierSteps()
    {
        WriteApp(
            """
                {
                  "id": "signatures",
                  "allowedContributers": ["app:owned"],
                  "taskId": "Task_2",
                  "minCount": 1
                }
            """
        );

        var step = await SigningStepOfTheUpgrade();

        Assert.Contains(
            """
                {
                  "id": "signatures",
                  "allowedContributors": ["app:owned"],
                  "taskIds": ["Task_2"],
                  "minCount": 1,
                  "actionRequiredToRead": "signature-access",
                  "actionRequiredToWrite": "signature-access"
                }
            """,
            _app.Read("config/applicationmetadata.json"),
            StringComparison.Ordinal
        );

        // The minCount applies in the task through the taskIds that replaced taskId, so the task is left alone.
        Assert.StartsWith(
            "Set actionRequiredToRead and actionRequiredToWrite",
            Assert.Single(step.Messages).Text,
            StringComparison.Ordinal
        );
        Assert.DoesNotContain("runDefaultValidator", _app.Read("config/process/process.bpmn"));
    }

    [Fact]
    public async Task SigningStepSeesThatTheReplacedTaskIdBindsTheDataTypeToAnotherTask()
    {
        WriteApp(
            """
                {
                  "id": "signatures",
                  "allowedContributors": ["app:owned"],
                  "actionRequiredToRead": "signature-access",
                  "actionRequiredToWrite": "signature-access",
                  "taskId": "Task_1"
                }
            """
        );

        var step = await SigningStepOfTheUpgrade();

        var todo = Assert.Single(step.Messages, message => message.Status == UpgradeMessageStatus.Todo);
        Assert.Contains(
            "since the taskIds of the data type 'signatures' do not list the task",
            todo.Text,
            StringComparison.Ordinal
        );
        Assert.DoesNotContain("minCount", _app.Read("config/applicationmetadata.json"));
        Assert.DoesNotContain("runDefaultValidator", _app.Read("config/process/process.bpmn"));
    }

    /// <summary>A v8 app with a data task and a signing task that lists the sign action.</summary>
    private void WriteApp(string signatureDataType)
    {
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
        _app.Write(
            "config/process/process.bpmn",
            Process(
                StartEvent("Start"),
                Task("Task_1", "data"),
                """
                    <bpmn:task id="Task_2" name="Signering">
                      <bpmn:extensionElements>
                        <altinn:taskExtension>
                          <altinn:taskType>signing</altinn:taskType>
                          <altinn:actions>
                            <altinn:action>sign</altinn:action>
                          </altinn:actions>
                          <altinn:signatureConfig>
                            <altinn:signatureDataType>signatures</altinn:signatureDataType>
                          </altinn:signatureConfig>
                        </altinn:taskExtension>
                      </bpmn:extensionElements>
                    </bpmn:task>
                """,
                EndEvent("End"),
                Flow("f1", "Start", "Task_1"),
                Flow("f2", "Task_1", "Task_2"),
                Flow("f3", "Task_2", "End")
            )
        );
        _app.Write(
            "config/authorization/policy.xml",
            Policy(
                Rule(
                    "1",
                    AnyOf(AllOf(SubjectOrg("ttd"))),
                    AnyOf(AllOf(ResourceOrg("ttd"), ResourceApp("myapp"))),
                    AnyOf(
                        AllOf(Action("read")),
                        AllOf(Action("write")),
                        AllOf(Action("complete")),
                        AllOf(Action("signature-access"))
                    )
                )
            )
        );
        _app.Write("config/applicationmetadata.json", Metadata(signatureDataType));
    }

    private async Task<UpgradeStep> SigningStepOfTheUpgrade()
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

        return Assert.Single(report.Steps, step => step.Name == "Signing tasks");
    }
}
