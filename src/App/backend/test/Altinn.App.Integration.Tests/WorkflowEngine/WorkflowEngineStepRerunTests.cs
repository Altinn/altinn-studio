using System.Net;
using Altinn.App.Api.Models;
using Altinn.Platform.Storage.Interface.Models;
using Xunit.Abstractions;
using AppProcessWorkflowFailure = Altinn.App.Core.Internal.Process.Elements.AppProcessWorkflowFailure;
using CoreProcessState = Altinn.App.Core.Internal.Process.Elements.AppProcessState;
using WorkflowActivityStatus = Altinn.App.Core.Internal.Process.Elements.WorkflowActivityStatus;

namespace Altinn.App.Integration.Tests.WorkflowEngine;

[Trait("Category", "Integration")]
[Collection(WorkflowEngineTestCollection.Name)]
public class WorkflowEngineStepRerunTests(ITestOutputHelper output)
{
    private const string Scenario = "workflow-engine-step-rerun";

    [Fact]
    public async Task ProcessNext_ServiceTaskSendWhoseAnswerIsLost_GoesOnAsItsFirstRunDecidedWithoutRunningAgain()
    {
        await using var fixture = await AppFixture.Create(output, TestApps.Basic, scenario: Scenario);
        string token = await fixture.Auth.GetUserToken(userId: 1337);
        using AppFixture.ReadApiResponse<Instance> instance = await CreateInstance(fixture, token);
        await PatchValidFormData(fixture, token, instance);
        using var toServiceTask = await fixture.Instances.ProcessNext(token, instance);
        Assert.Contains(toServiceTask.Response.StatusCode, new[] { HttpStatusCode.OK, HttpStatusCode.Accepted });
        await WaitForIdle(fixture, token, instance);

        string logs = await fixture.GetSnapshotAppLogs();
        Assert.Contains("StepRerun.AnswerLost", logs);
        Assert.DoesNotContain("StepRerun.Decide.Run2", logs);
        Assert.DoesNotContain("StepRerun.Decide.Unexpected", logs);

        using var download = await fixture.Instances.Download(token, instance);
        Instance stored = Assert.IsType<Instance>(download.Instance.Data.Model);
        Assert.NotNull(stored.Process.Ended);
        Assert.Equal("run-1", stored.DataValues?.GetValueOrDefault("decidedBy"));
    }

    private static async Task<AppFixture.ReadApiResponse<Instance>> CreateInstance(AppFixture fixture, string token)
    {
        using var instantiationResponse = await fixture.Instances.PostSimplified(
            token,
            new InstantiationInstance { InstanceOwner = new InstanceOwner { PartyId = "501337" } }
        );
        var readInstantiationResponse = await instantiationResponse.Read<Instance>();
        Assert.Equal(HttpStatusCode.Created, readInstantiationResponse.Response.StatusCode);
        var instance = Assert.IsType<Instance>(readInstantiationResponse.Data.Model);
        Assert.Equal("Task_1", instance.Process.CurrentTask?.ElementId);
        return readInstantiationResponse;
    }

    private static async Task PatchValidFormData(
        AppFixture fixture,
        string token,
        AppFixture.ReadApiResponse<Instance> instance
    )
    {
        var model = Assert.IsType<Instance>(instance.Data.Model);
        Guid dataElementId = Guid.Parse(model.Data.Single(d => d.DataType == "model").Id);
        using var patchResponse = await fixture.Instances.PatchFormData(
            token,
            instance,
            new DataPatchRequestMultiple
            {
                Patches =
                [
                    new(
                        dataElementId,
                        JsonPatchOperation.ParseList(
                            """
                            [
                                { "op": "replace", "path": "/property1", "value": "2" },
                                { "op": "replace", "path": "/property2", "value": "2" }
                            ]
                            """
                        )
                    ),
                ],
                IgnoredValidators = null,
            }
        );
        using var readPatchResponse = await patchResponse.Read<DataPatchResponseMultiple>();
        Assert.Equal(HttpStatusCode.OK, readPatchResponse.Response.StatusCode);
    }

    private static async Task WaitForIdle(
        AppFixture fixture,
        string token,
        AppFixture.ReadApiResponse<Instance> instance
    )
    {
        DateTimeOffset deadline = DateTimeOffset.UtcNow + TimeSpan.FromSeconds(60);
        WorkflowActivityStatus? lastSeenStatus = null;
        while (DateTimeOffset.UtcNow < deadline)
        {
            using var processResponse = await fixture.Instances.GetProcess(token, instance);
            using var process = await processResponse.Read<CoreProcessState>();
            lastSeenStatus = process.Data.Model?.Workflow?.Status;
            if (lastSeenStatus == WorkflowActivityStatus.Idle)
            {
                return;
            }

            if (lastSeenStatus == WorkflowActivityStatus.Failed)
            {
                AppProcessWorkflowFailure? failure = process.Data.Model?.Workflow?.Failure;
                Assert.Fail($"The transition failed: {failure?.Kind} (workflow {failure?.WorkflowId}).");
            }

            await Task.Delay(TimeSpan.FromMilliseconds(500));
        }

        Assert.Fail($"The transition did not settle within the deadline (last seen status: {lastSeenStatus}).");
    }
}
