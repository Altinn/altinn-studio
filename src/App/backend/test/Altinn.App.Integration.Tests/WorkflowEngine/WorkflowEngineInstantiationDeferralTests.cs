using System.Diagnostics;
using System.Net;
using Altinn.App.Api.Models;
using Altinn.Platform.Storage.Interface.Models;
using Xunit.Abstractions;
using CoreProcessState = Altinn.App.Core.Internal.Process.Elements.AppProcessState;
using WorkflowActivityStatus = Altinn.App.Core.Internal.Process.Elements.WorkflowActivityStatus;

namespace Altinn.App.Integration.Tests.WorkflowEngine;

[Trait("Category", "Integration")]
[Collection(WorkflowEngineTestCollection.Name)]
public class WorkflowEngineInstantiationDeferralTests(ITestOutputHelper output, AppFixtureClassFixture classFixture)
    : IClassFixture<AppFixtureClassFixture>
{
    [Fact]
    public async Task PostSimplified_WhenTheFirstTaskDefersPastTheDeadline_AnswersCreatedAndStartsTheTaskLater()
    {
        await using var fixtureScope = await classFixture.Get(
            output,
            TestApps.Basic,
            scenario: "workflow-engine-instantiation-deferral"
        );
        var fixture = fixtureScope.Fixture;

        string token = await fixture.Auth.GetUserToken(userId: 1337);

        // The start stage defers for 65 seconds, past the minute the instantiation deadline allows. The deferral
        // ends the deadline, so the request answers once the workflow parks, and does not fail the instance.
        var stopwatch = Stopwatch.StartNew();
        using var instantiationResponse = await fixture.Instances.PostSimplified(
            token,
            new InstantiationInstance { InstanceOwner = new InstanceOwner { PartyId = "501337" } }
        );
        using var instance = await instantiationResponse.Read<Instance>();
        stopwatch.Stop();

        Assert.Equal(HttpStatusCode.Created, instance.Response.StatusCode);
        Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(30), $"Instantiation answered after {stopwatch.Elapsed}");
        Assert.Equal("Task_1", instance.Data.Model!.Process.CurrentTask!.ElementId);

        using (var parkedResponse = await fixture.Instances.GetProcess(token, instance))
        using (var parked = await parkedResponse.Read<CoreProcessState>())
        {
            Assert.Equal(WorkflowActivityStatus.Processing, parked.Data.Model!.Workflow!.Status);
        }

        // The stage's next check comes after the deadline would have passed, and the task start then completes.
        DateTimeOffset giveUp = DateTimeOffset.UtcNow + TimeSpan.FromSeconds(120);
        WorkflowActivityStatus? lastSeenStatus = null;
        while (DateTimeOffset.UtcNow < giveUp)
        {
            using var processResponse = await fixture.Instances.GetProcess(token, instance);
            using var process = await processResponse.Read<CoreProcessState>();
            lastSeenStatus = process.Data.Model?.Workflow?.Status;
            if (lastSeenStatus != WorkflowActivityStatus.Processing)
            {
                break;
            }

            await Task.Delay(TimeSpan.FromSeconds(1));
        }

        Assert.Equal(WorkflowActivityStatus.Idle, lastSeenStatus);

        string logs = await fixture.GetSnapshotAppLogs();
        int deferred = logs.IndexOf("DeferringStart.Run1.Defer", StringComparison.Ordinal);
        int completed = logs.IndexOf("DeferringStart.Run2.Completed", StringComparison.Ordinal);
        Assert.True(deferred >= 0 && completed > deferred, $"Expected a deferral, then a completion, in:\n{logs}");
        Assert.DoesNotContain("DeferringStart.Run3", logs);
    }
}
