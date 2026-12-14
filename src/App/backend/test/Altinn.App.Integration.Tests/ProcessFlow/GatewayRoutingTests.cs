using Altinn.App.Core.Internal.Process.Elements;
using Altinn.App.Integration.Tests.WorkflowEngine;
using Xunit.Abstractions;

namespace Altinn.App.Integration.Tests.ProcessFlow;

/// <summary>
/// Gateways decide where process/next goes from the form data as Storage holds it, against Localtest and the
/// workflow engine. Task_1 routes on <c>property1</c> through an expression gateway, then on <c>quantity</c> through
/// the app's own gateway. See the scenario's process.bpmn.
/// </summary>
[Trait("Category", "Integration")]
[Collection(WorkflowEngineTestCollection.Name)]
public sealed class GatewayRoutingTests(ITestOutputHelper output, AppFixtureClassFixture classFixture)
    : IClassFixture<AppFixtureClassFixture>
{
    private const string Scenario = "gateway-routing";

    [Fact]
    public async Task ProcessNext_GatewaysRouteOnTheFormDataPatchedJustBefore()
    {
        await using var fixtureScope = await classFixture.Get(output, TestApps.Basic, scenario: Scenario);
        using var session = await InstanceSession.Start(fixtureScope.Fixture);

        // The model's defaults would route to EndEvent_1, and with property1 alone to Task_ReviewLow.
        (await session.Patch(("property1", "review"), ("quantity", 10))).Ok();
        AppProcessState moved = (await session.Next()).Ok();

        Assert.Equal("Task_ReviewHigh", moved.CurrentTask?.ElementId);
        Assert.Equal("Task_ReviewHigh", (await session.Reload()).Process.CurrentTask.ElementId);
    }
}
