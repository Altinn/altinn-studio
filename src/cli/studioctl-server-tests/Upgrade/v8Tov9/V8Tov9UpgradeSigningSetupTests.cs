using Altinn.Studio.Cli.Upgrade;
using Altinn.Studio.Cli.Upgrade.v8Tov9;
using static Studioctl.Tests.Upgrade.v8Tov9.BpmnBuilder;
using static Studioctl.Tests.Upgrade.v8Tov9.PolicyXmlBuilder;

namespace Studioctl.Tests.Upgrade.v8Tov9;

/// <summary>
/// Runs the signing step and the taskIds and allowedContributors steps in the order the upgrade has them, to show
/// that the signing step reads a v8 data type as those steps leave it, and that they accept what it changes.
/// </summary>
public sealed class V8Tov9UpgradeSigningSetupTests : IDisposable
{
    private readonly TempAppFolder _app = new();

    public void Dispose() => _app.Dispose();

    [Fact]
    public async Task SigningStepReadsTheTaskIdAndContributorsThatTheLaterStepsRename()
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

        // The minCount applies in the task through the taskIds that replace taskId, so the task is left alone.
        Assert.StartsWith(
            "Set actionRequiredToRead and actionRequiredToWrite",
            Assert.Single(step.Findings).Message,
            StringComparison.Ordinal
        );
        Assert.DoesNotContain("runDefaultValidator", _app.Read("config/process/process.bpmn"));
    }

    [Fact]
    public async Task SigningStepSeesThatTheTaskIdBindsTheDataTypeToAnotherTask()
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

        var todo = Assert.Single(step.Findings, finding => finding.Kind == UpgradeFindingKind.Manual);
        Assert.Contains(
            "since the taskIds of the data type 'signatures' do not list the task",
            todo.Message,
            StringComparison.Ordinal
        );
        Assert.DoesNotContain("minCount", _app.Read("config/applicationmetadata.json"));
        Assert.DoesNotContain("runDefaultValidator", _app.Read("config/process/process.bpmn"));
    }

    [Fact]
    public async Task LaterStepsAcceptTheTaskIdsAndContributorsThatTheSigningStepAdds()
    {
        WriteApp(
            """    { "id": "model", "taskId": "Task_1", "allowedContributers": ["org:ttd"] }""",
            """    { "id": "signatures" }"""
        );

        await SigningStepOfTheUpgrade();

        Assert.Equal(
            Metadata(
                """    { "id": "model", "taskIds": ["Task_1"], "allowedContributors": ["org:ttd"] }""",
                """    { "id": "signatures", "allowedContributors": ["app:owned"], "actionRequiredToRead": "signature-access", "actionRequiredToWrite": "signature-access", "taskIds": ["Task_2"], "minCount": 1 }"""
            ),
            _app.Read("config/applicationmetadata.json")
        );
    }

    [Theory]
    [InlineData("[]")]
    [InlineData("null")]
    public async Task RenameStepRenamesALegacyContributorListThatListedNothing(string listed)
    {
        WriteApp(
            $$"""    { "id": "signatures", "allowedContributers": {{listed}}, "taskIds": ["Task_2"], "minCount": 1 }"""
        );

        await SigningStepOfTheUpgrade();

        Assert.Equal(
            Metadata(
                """    { "id": "signatures", "allowedContributors": ["app:owned"], "taskIds": ["Task_2"], "minCount": 1, "actionRequiredToRead": "signature-access", "actionRequiredToWrite": "signature-access" }"""
            ),
            _app.Read("config/applicationmetadata.json")
        );
    }

    [Fact]
    public async Task LaterStepsAcceptTheDataTypeThatTheSigningStepAdds()
    {
        WriteApp(
            """    { "id": "model", "taskId": "Task_1", "allowedContributers": ["org:ttd"] }""",
            """    { "id": "signatures", "taskId": "Task_2", "minCount": 1 }"""
        );
        // The second signing task is reached only by rejecting the first, and an instance goes on from it to the first.
        _app.Write(
            "config/process/process.bpmn",
            Process(
                SigningSetupMigrationTests.SigningTask("Task_2", "", signeeStates: null),
                SigningSetupMigrationTests.SigningTask("Task_3", "", signeeStates: null, actions: ["reject"]),
                StartEvent("Start"),
                Gateway("Gateway_1", "f2", "f4"),
                EndEvent("End"),
                Flow("f0", "Start", "Task_2"),
                Flow("f1", "Task_2", "Gateway_1"),
                ConditionalFlow("f2", "Gateway_1", "Task_3", "[\"equals\", [\"gatewayAction\"], \"reject\"]"),
                Flow("f3", "Task_3", "Task_2"),
                ConditionalFlow("f4", "Gateway_1", "End", "[\"equals\", [\"gatewayAction\"], \"sign\"]")
            )
        );

        await SigningStepOfTheUpgrade();

        Assert.Equal(
            Metadata(
                """    { "id": "model", "taskIds": ["Task_1"], "allowedContributors": ["org:ttd"] }""",
                """    { "id": "signatures", "taskIds": ["Task_2"], "minCount": 1, "allowedContributors": ["app:owned"], "actionRequiredToRead": "signature-access", "actionRequiredToWrite": "signature-access" }""",
                """    { "id": "signatures-Task_3", "allowedContentTypes": ["application/json"], "allowedContributors": ["app:owned"], "actionRequiredToRead": "signature-access", "actionRequiredToWrite": "signature-access", "taskIds": ["Task_3"], "maxCount": 0, "minCount": 0 }"""
            ),
            _app.Read("config/applicationmetadata.json")
        );
    }

    /// <summary>A v8 app with a data task and a signing task that lists the sign action.</summary>
    private void WriteApp(params string[] dataTypes)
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
        _app.Write("config/applicationmetadata.json", Metadata(dataTypes));
    }

    private async Task<UpgradeStep> SigningStepOfTheUpgrade()
    {
        string[] steps = ["app.signingSetup", "app.dataTypeTaskIds", "app.allowedContributors"];
        var rules = new AppMigrations(_app.App, new CSharpMigrations(_app.App))
            .AfterLayouts(api: null, restore: null)
            .Where(rule => steps.Contains(rule.Id))
            .ToList();
        Assert.Equal(steps, rules.Select(rule => rule.Id));

        var report = new UpgradeReport();
        await _app.Pipeline(report, TestContext.Current.CancellationToken).Run(rules);

        Assert.Equal(steps, report.Steps.Select(step => step.RuleId));
        Assert.DoesNotContain(report.Findings, finding => finding.IsFailure);
        return report.Steps[0];
    }
}
