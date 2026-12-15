using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Altinn.App.Core.Internal.Process.Elements;
using Altinn.App.Core.Models.Validation;
using Altinn.App.Integration.Tests.WorkflowEngine;
using Altinn.Platform.Storage.Interface.Enums;
using Altinn.Platform.Storage.Interface.Models;
using Xunit.Abstractions;

namespace Altinn.App.Integration.Tests.ProcessFlow;

/// <summary>
/// process/next validates the task before it moves the process, and refuses with the issues when any is an error.
/// Task_1 has a validator that runs on every patch, one that runs only on submit, and the built-in check that
/// at least one attachment is uploaded. Task_2 has a reviewer's validator, and a reject back to Task_1.
/// </summary>
[Trait("Category", "Integration")]
[Collection(WorkflowEngineTestCollection.Name)]
public sealed class TaskValidationTests(ITestOutputHelper output, AppFixtureClassFixture classFixture)
    : IClassFixture<AppFixtureClassFixture>
{
    private const string Scenario = "task-validation";
    private static readonly JsonSerializerOptions _webOptions = new(JsonSerializerDefaults.Web);

    [Fact]
    public async Task ProcessNext_WithErrors_RefusesWithEveryErrorAndLeavesTheInstanceUntouched()
    {
        await using var fixtureScope = await classFixture.Get(output, TestApps.Basic, scenario: Scenario);
        await ResetProbe(fixtureScope.Fixture);
        using var session = await InstanceSession.Start(fixtureScope.Fixture);
        Instance before = await session.Reload();

        var refused = await session.Next();

        JsonElement problem = refused.Problem(HttpStatusCode.Conflict);
        Assert.Equal("Validation failed for task", problem.GetProperty("title").GetString());
        Assert.Equal("2 validation errors found for task Task_1", problem.GetProperty("detail").GetString());
        var issues = problem.GetProperty("validationIssues").Deserialize<List<ValidationIssueWithSource>>(_webOptions)!;
        AssertErrors(issues, "property1-required", ValidationIssueCodes.InstanceCodes.TooFewDataElementsOfType);
        ValidationIssueWithSource missingAttachment = issues.Single(i =>
            i.Code == ValidationIssueCodes.InstanceCodes.TooFewDataElementsOfType
        );
        Assert.Equal("attachment", missingAttachment.CustomTextParameters?["dataType"]);
        ValidationIssueWithSource missingField = issues.Single(i => i.Code == "property1-required");
        Assert.Equal(session.ModelElementId, missingField.DataElementId);
        Assert.Equal("property1", missingField.Field);
        Assert.Contains("FormFieldsValidator", missingField.Source);

        // The refusal happens before anything is enqueued: no claim, no task-end hook, no new process state.
        Instance after = await session.Reload();
        Assert.Equal(ProcessStatus.Idle, after.Process.Status);
        Assert.Equal("Task_1", after.Process.CurrentTask.ElementId);
        Assert.Equal(before.Process.CurrentTask.Flow, after.Process.CurrentTask.Flow);
        Assert.Equal(before.LastChanged, after.LastChanged);
        Assert.Empty((await GetProbe(fixtureScope.Fixture)).EndedTasks);

        // The validate endpoint reports the same errors the refusal named, so the frontend can show them up front.
        List<ValidationIssueWithSource> validated = (await session.Validate()).Ok();
        AssertErrors(validated, "property1-required", ValidationIssueCodes.InstanceCodes.TooFewDataElementsOfType);

        // Fixing both moves the process, and the task-end hook runs exactly once.
        (await session.Patch(("property1", "filled in"))).Ok();
        (await session.Upload("attachment", "evidence.txt", "evidence")).Ok();
        Assert.Equal("Task_2", (await session.Next()).Ok().CurrentTask?.ElementId);
        Assert.Equal(["Task_1"], (await GetProbe(fixtureScope.Fixture)).EndedTasks);
    }

    [Fact]
    public async Task Patch_ReportsOnlyIncrementalIssues_AndProcessNextStillRunsTheSubmitOnlyValidator()
    {
        await using var fixtureScope = await classFixture.Get(output, TestApps.Basic, scenario: Scenario);
        await ResetProbe(fixtureScope.Fixture);
        using var session = await InstanceSession.Start(fixtureScope.Fixture);
        (await session.Upload("attachment", "evidence.txt", "evidence")).Ok();

        var patched = (await session.Patch(("property1", "filled in"), ("property3", "forbidden"))).Ok();

        // The patch reruns the incremental validator, which now has nothing to report, and leaves the submit-only
        // validator out entirely: the user sees a clean form.
        ValidationSourcePair formFields = Assert.Single(
            patched.ValidationIssues,
            pair => pair.Source.Contains("FormFieldsValidator", StringComparison.Ordinal)
        );
        Assert.Empty(formFields.Issues);
        Assert.DoesNotContain(
            patched.ValidationIssues,
            pair => pair.Source.Contains("SubmitOnlyValidator", StringComparison.Ordinal)
        );
        Assert.Equal(0, (await GetProbe(fixtureScope.Fixture)).SubmitOnlyRuns);

        var refused = await session.Next();
        JsonElement problem = refused.Problem(HttpStatusCode.Conflict);
        var issues = problem.GetProperty("validationIssues").Deserialize<List<ValidationIssueWithSource>>(_webOptions)!;
        ValidationIssueWithSource forbidden = AssertErrors(issues, "property3-forbidden").Single();
        Assert.Contains("SubmitOnlyValidator", forbidden.Source);
        Assert.True(forbidden.NoIncrementalUpdates);
        Assert.Equal("Task_1", (await session.Reload()).Process.CurrentTask.ElementId);

        (await session.Patch(("property3", "fine"))).Ok();
        Assert.Equal("Task_2", (await session.Next()).Ok().CurrentTask?.ElementId);
    }

    [Fact]
    public async Task Reject_SkipsValidation_AndTheFormTaskIsValidatedAgainOnTheNewVisit()
    {
        await using var fixtureScope = await classFixture.Get(output, TestApps.Basic, scenario: Scenario);
        await ResetProbe(fixtureScope.Fixture);
        using var session = await InstanceSession.Start(fixtureScope.Fixture);
        (await session.Upload("attachment", "evidence.txt", "evidence")).Ok();
        (await session.Patch(("property1", "filled in"), ("property2", "needs-rework"))).Ok();
        Assert.Equal("Task_2", (await session.Next()).Ok().CurrentTask?.ElementId);

        // The reviewer cannot approve...
        var refused = await session.Next();
        var issues = refused
            .Problem(HttpStatusCode.Conflict)
            .GetProperty("validationIssues")
            .Deserialize<List<ValidationIssueWithSource>>(_webOptions)!;
        AssertErrors(issues, "rework-requested");

        // ...but can send it back, which abandons Task_2 without validating it.
        AppProcessState rejected = (await session.Next("reject")).Ok();
        Assert.Equal("Task_1", rejected.CurrentTask?.ElementId);
        Assert.Equal(["Task_1"], (await GetProbe(fixtureScope.Fixture)).EndedTasks);

        // Back in Task_1, its own rules apply again on the new visit.
        (await session.Patch(("property1", null))).Ok();
        AssertErrors(
            (await session.Next())
                .Problem(HttpStatusCode.Conflict)
                .GetProperty("validationIssues")
                .Deserialize<List<ValidationIssueWithSource>>(_webOptions)!,
            "property1-required"
        );

        // A warning is shown but does not block.
        var reworked = (await session.Patch(("property1", "filled in"), ("property2", "ok"))).Ok();
        ValidationIssueWithSource warning = Assert.Single(reworked.ValidationIssues.SelectMany(pair => pair.Issues));
        Assert.Equal(ValidationIssueSeverity.Warning, warning.Severity);
        Assert.Equal("property2-short", warning.Code);
        Assert.Equal("Task_2", (await session.Next()).Ok().CurrentTask?.ElementId);

        AppProcessState ended = (await session.Next()).Ok();
        Assert.Equal("EndEvent_1", ended.EndEvent);
        Assert.Equal(["Task_1", "Task_1", "Task_2"], (await GetProbe(fixtureScope.Fixture)).EndedTasks);
    }

    /// <summary>Asserts the errors among the issues are exactly these codes, and returns them.</summary>
    private static List<ValidationIssueWithSource> AssertErrors(
        IEnumerable<ValidationIssueWithSource> issues,
        params string[] expectedCodes
    )
    {
        List<ValidationIssueWithSource> errors = issues
            .Where(issue => issue.Severity == ValidationIssueSeverity.Error)
            .ToList();
        Assert.Equal(expectedCodes.Order(), errors.Select(error => error.Code).Order());
        return errors;
    }

    private static async Task ResetProbe(AppFixture fixture)
    {
        using var response = await fixture.GetDirectAppClient().PostAsync("/test/task-validation/reset", content: null);
        response.EnsureSuccessStatusCode();
    }

    private static async Task<ProbeState> GetProbe(AppFixture fixture) =>
        await fixture.GetDirectAppClient().GetFromJsonAsync<ProbeState>("/test/task-validation/state", _webOptions)
        ?? throw new InvalidOperationException("The task-validation probe returned no state.");

    private sealed record ProbeState(int SubmitOnlyRuns, string[] EndedTasks);
}
