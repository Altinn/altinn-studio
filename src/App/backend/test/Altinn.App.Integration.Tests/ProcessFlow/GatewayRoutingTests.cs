using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Altinn.App.Core.Internal.Process.Elements;
using Altinn.App.Integration.Tests.WorkflowEngine;
using Altinn.Platform.Storage.Interface.Enums;
using Altinn.Platform.Storage.Interface.Models;
using Xunit.Abstractions;

namespace Altinn.App.Integration.Tests.ProcessFlow;

/// <summary>
/// Exclusive gateways decide where process/next goes, from the data the request sees. Task_1 routes on
/// <c>property1</c> through an expression gateway with a default flow; a review goes on through a second gateway
/// that the app's own code decides on <c>quantity</c>; and the standard task loops back to Task_1 on
/// <c>property2</c>. See the scenario's process.bpmn.
/// </summary>
[Trait("Category", "Integration")]
[Collection(WorkflowEngineTestCollection.Name)]
public sealed class GatewayRoutingTests(ITestOutputHelper output, AppFixtureClassFixture classFixture)
    : IClassFixture<AppFixtureClassFixture>
{
    private const string Scenario = "gateway-routing";
    private static readonly JsonSerializerOptions _webOptions = new(JsonSerializerDefaults.Web);

    [Theory]
    [InlineData(null, 1, "Task_Standard")]
    [InlineData("something else", 1, "Task_Standard")]
    [InlineData("fast", 1, "Task_Fast")]
    [InlineData("review", 9, "Task_ReviewLow")]
    [InlineData("review", 10, "Task_ReviewHigh")]
    public async Task ProcessNext_RoutesOnTheDataPatchedJustBefore(string? route, int quantity, string expectedTask)
    {
        await using var fixtureScope = await classFixture.Get(output, TestApps.Basic, scenario: Scenario);
        await ResetProbe(fixtureScope.Fixture);
        using var session = await InstanceSession.Start(fixtureScope.Fixture);

        (await session.Patch(("property1", route), ("quantity", quantity))).Ok();
        AppProcessState moved = (await session.Next()).Ok();

        Assert.Equal(expectedTask, moved.CurrentTask?.ElementId);
        Instance stored = await session.Reload();
        Assert.Equal(expectedTask, stored.Process.CurrentTask.ElementId);
        Assert.Equal(ProcessStatus.Idle, stored.Process.Status);

        GatewayCall[] calls = await GetGatewayCalls(fixtureScope.Fixture);
        if (route == "review")
        {
            // The app's gateway runs once, in the request, with every flow it lists, and sees the patched quantity.
            GatewayCall call = Assert.Single(calls);
            Assert.Equal("Gateway_Review", call.GatewayId);
            Assert.Equal(["Flow_ReviewHigh", "Flow_ReviewLow"], call.OfferedFlows);
            Assert.Null(call.Action);
            Assert.Equal("model", call.DataTypeId);
            Assert.Equal("Task_1", call.CurrentTask);
            Assert.Equal(quantity, call.Quantity);
        }
        else
        {
            // A route that never reaches the app's gateway does not run its code.
            Assert.Empty(calls);
        }

        AppProcessState ended = (await session.Next()).Ok();
        Assert.Null(ended.CurrentTask);
        Assert.Equal("EndEvent_1", ended.EndEvent);
        Assert.NotNull((await session.Reload()).Process.Ended);
    }

    [Fact]
    public async Task ProcessNext_WhenTwoFlowsMatch_RefusesAndLeavesTheInstanceReadyForAFix()
    {
        await using var fixtureScope = await classFixture.Get(output, TestApps.Basic, scenario: Scenario);
        await ResetProbe(fixtureScope.Fixture);
        using var session = await InstanceSession.Start(fixtureScope.Fixture);

        (await session.Patch(("property1", "ambiguous"))).Ok();
        Instance before = await session.Reload();

        var refused = await session.Next();
        JsonElement problem = refused.Problem(HttpStatusCode.InternalServerError);
        Assert.Equal("The process could not move on from the current task.", problem.GetProperty("title").GetString());
        // The client gets no detail of the process definition, only that the transition could not be prepared.
        Assert.DoesNotContain("Flow_", refused.Body);
        Assert.DoesNotContain("Gateway_", refused.Body);

        // Nothing was claimed or moved: the instance is idle in Task_1, as it was, and the custom gateway after the
        // refused one never ran.
        Instance after = await session.Reload();
        Assert.Equal(ProcessStatus.Idle, after.Process.Status);
        Assert.Equal("Task_1", after.Process.CurrentTask.ElementId);
        Assert.Equal(before.Process.CurrentTask.Flow, after.Process.CurrentTask.Flow);
        Assert.Equal(before.Process.CurrentTask.Started, after.Process.CurrentTask.Started);
        AppProcessState process = (await session.GetProcess()).Ok();
        Assert.NotEqual(WorkflowActivityStatus.Failed, process.Workflow?.Status);
        Assert.Empty(await GetGatewayCalls(fixtureScope.Fixture));

        // The user fixes the data and moves on, with no resume and nothing left over from the refused attempt.
        (await session.Patch(("property1", "fast"))).Ok();
        AppProcessState moved = (await session.Next()).Ok();
        Assert.Equal("Task_Fast", moved.CurrentTask?.ElementId);
    }

    [Fact]
    public async Task ProcessNext_GatewayLoopsBackToTheFormTask_ThenRoutesOnTheChangedData()
    {
        await using var fixtureScope = await classFixture.Get(output, TestApps.Basic, scenario: Scenario);
        await ResetProbe(fixtureScope.Fixture);
        using var session = await InstanceSession.Start(fixtureScope.Fixture);
        int firstVisitFlow = session.Created.Process.CurrentTask.Flow!.Value;

        (await session.Patch(("property2", "again"))).Ok();
        Assert.Equal("Task_Standard", (await session.Next()).Ok().CurrentTask?.ElementId);

        AppProcessState back = (await session.Next()).Ok();
        Assert.Equal("Task_1", back.CurrentTask?.ElementId);
        Instance revisited = await session.Reload();
        // A gateway back to a task is a new visit: the flow number counts on, and the form data is the same element
        // with what the user entered on the first visit.
        Assert.True(
            revisited.Process.CurrentTask.Flow > firstVisitFlow + 1,
            $"Expected flow after {firstVisitFlow + 1}, got {revisited.Process.CurrentTask.Flow}"
        );
        Assert.Equal(session.ModelElementId, Assert.Single(revisited.Data, d => d.DataType == "model").Id);
        Assert.Equal("again", (await session.ReadModel()).GetProperty("property2").GetString());

        // Task_1 owns the form data again, so the user can change it, and the route follows the new data.
        (await session.Patch(("property1", "review"), ("property2", null), ("quantity", 12))).Ok();
        AppProcessState reviewed = (await session.Next()).Ok();
        Assert.Equal("Task_ReviewHigh", reviewed.CurrentTask?.ElementId);
        GatewayCall call = Assert.Single(await GetGatewayCalls(fixtureScope.Fixture));
        Assert.Equal(12, call.Quantity);
        Assert.Equal("Flow_ReviewHigh", call.ChosenFlow);

        Assert.Equal("EndEvent_1", (await session.Next()).Ok().EndEvent);
    }

    private static async Task ResetProbe(AppFixture fixture)
    {
        using var response = await fixture.GetDirectAppClient().PostAsync("/test/gateway-routing/reset", content: null);
        response.EnsureSuccessStatusCode();
    }

    private static async Task<GatewayCall[]> GetGatewayCalls(AppFixture fixture) =>
        await fixture.GetDirectAppClient().GetFromJsonAsync<GatewayCall[]>("/test/gateway-routing/calls", _webOptions)
        ?? throw new InvalidOperationException("The gateway probe returned no calls.");

    private sealed record GatewayCall(
        string GatewayId,
        string[] OfferedFlows,
        string? Action,
        string? DataTypeId,
        string CurrentTask,
        decimal Quantity,
        string ChosenFlow
    );
}
