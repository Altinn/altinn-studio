using System.Net.Http.Json;
using System.Text.Json;
using Altinn.App.Integration.Tests.WorkflowEngine;
using Altinn.Platform.Storage.Interface.Models;
using Xunit.Abstractions;

namespace Altinn.App.Integration.Tests.ProcessFlow;

/// <summary>
/// process/next validates Task_1 before it hands the move to the workflow engine, so a refusal leaves nothing behind
/// in Localtest's Storage and runs no task-end hook.
/// </summary>
[Trait("Category", "Integration")]
[Collection(WorkflowEngineTestCollection.Name)]
public sealed class TaskValidationTests(ITestOutputHelper output, AppFixtureClassFixture classFixture)
    : IClassFixture<AppFixtureClassFixture>
{
    private const string Scenario = "task-validation";

    [Fact]
    public async Task ProcessNext_RefusedByValidation_LeavesTheInstanceUnchangedForARetry()
    {
        await using var fixtureScope = await classFixture.Get(output, TestApps.Basic, scenario: Scenario);
        await ResetEndedTasks(fixtureScope.Fixture);
        using var session = await InstanceSession.Start(fixtureScope.Fixture);
        Instance before = await session.Reload();

        var issues = (await session.Next()).ValidationIssues();

        Assert.Contains(issues, issue => issue.Code == "property1-required");
        Instance after = await session.Reload();
        Assert.Equal(StoredWrites(before), StoredWrites(after));
        Assert.Empty(await GetEndedTasks(fixtureScope.Fixture));

        (await session.Patch(("property1", "filled in"))).Ok();
        Assert.Equal("EndEvent_1", (await session.Next()).Ok().EndEvent);
        Assert.Equal(["Task_1"], await GetEndedTasks(fixtureScope.Fixture));
    }

    // Reads change the read status, so compare only what a write would change.
    private static string StoredWrites(Instance instance) =>
        JsonSerializer.Serialize(
            new
            {
                instance.Process,
                instance.DataValues,
                instance.PresentationTexts,
                instance.LastChanged,
                Data = instance.Data.Select(dataElement => new { dataElement.Id, dataElement.LastChanged }),
            }
        );

    private static async Task ResetEndedTasks(AppFixture fixture)
    {
        using var response = await fixture.GetDirectAppClient().PostAsync("/test/task-validation/reset", content: null);
        response.EnsureSuccessStatusCode();
    }

    private static async Task<string[]> GetEndedTasks(AppFixture fixture) =>
        await fixture
            .GetDirectAppClient()
            .GetFromJsonAsync<string[]>("/test/task-validation/ended-tasks", JsonSerializerOptions.Web)
        ?? throw new InvalidOperationException("The task-validation probe returned no ended tasks.");
}
