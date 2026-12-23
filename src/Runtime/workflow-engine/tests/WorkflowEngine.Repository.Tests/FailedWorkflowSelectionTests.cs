using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Npgsql;
using WorkflowEngine.Data;
using WorkflowEngine.Data.Constants;
using WorkflowEngine.Data.Context;
using WorkflowEngine.Data.Repository;
using WorkflowEngine.Models;
using WorkflowEngine.Repository.Tests.Fixtures;
using WorkflowEngine.Resilience;

namespace WorkflowEngine.Repository.Tests;

/// <summary>
/// Tests for grouping a namespace's failed workflows by how they failed, and for resuming one such group.
/// </summary>
[Collection(PostgresCollection.Name)]
public sealed class FailedWorkflowSelectionTests(PostgresFixture fixture) : IAsyncLifetime
{
    private const string Ns = "failures";
    private const string Step = "SavePdf";
    private const string NullReference = "System.NullReferenceException";

    private static readonly DateTimeOffset _t0 = new(2026, 11, 20, 12, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset _resumedAt = _t0.AddHours(2);

    public async ValueTask InitializeAsync() => await fixture.Reset();

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    [Fact]
    public async Task GetFailureGroups_GroupsByStepStatusAndErrorType_LargestFirst()
    {
        await using var context = fixture.CreateDbContext();
        var repo = fixture.CreateRepository();

        await Fail(repo, context, _t0, message: "first");
        await Fail(repo, context, _t0.AddMinutes(1), message: "second");
        var newest = await Fail(repo, context, _t0.AddMinutes(2), message: "third");
        await Fail(repo, context, _t0.AddMinutes(3), errorType: "System.TimeoutException");
        await Fail(repo, context, _t0.AddMinutes(4), httpStatusCode: 503);
        await Fail(repo, context, _t0.AddMinutes(5), step: "SendReceipt");
        await Fail(repo, context, _t0.AddMinutes(6), httpStatusCode: null, errorType: null);

        var groups = await repo.GetFailureGroups(Ns, null, null, 100, 20, TestContext.Current.CancellationToken);

        Assert.Equal(5, groups.Count);
        var largest = groups[0];
        Assert.Equal(Step, largest.StepOperationId);
        Assert.Equal(500, largest.HttpStatusCode);
        Assert.Equal(NullReference, largest.ErrorType);
        Assert.Equal(3, largest.Count);
        Assert.Equal(_t0, largest.FirstFailedAt);
        Assert.Equal(_t0.AddMinutes(2), largest.LastFailedAt);
        Assert.Equal("third", largest.SampleMessage);
        Assert.Equal(newest.DatabaseId, largest.SampleWorkflowId);
        Assert.Equal(newest.CollectionKey, largest.SampleCollectionKey);
        Assert.Empty(largest.StepLabels);

        Assert.All(groups.Skip(1), group => Assert.Equal(1, group.Count));
        Assert.Contains(groups, group => group.ErrorType == "System.TimeoutException");
        Assert.Contains(groups, group => group.HttpStatusCode == 503);
        Assert.Contains(groups, group => group.StepOperationId == "SendReceipt");
        Assert.Contains(groups, group => group.HttpStatusCode is null && group.ErrorType is null);
    }

    [Fact]
    public async Task GetFailureGroups_CountsOnlyFailedWorkflowsOfTheNamespaceInTheWindow()
    {
        await using var context = fixture.CreateDbContext();
        var repo = fixture.CreateRepository();

        await Fail(repo, context, _t0);
        await Fail(repo, context, _t0.AddMinutes(10));
        await Fail(repo, context, _t0.AddMinutes(20));
        await Fail(repo, context, _t0, ns: "another-app");
        foreach (
            var status in new[]
            {
                PersistentItemStatus.Canceled,
                PersistentItemStatus.DependencyFailed,
                PersistentItemStatus.Requeued,
            }
        )
        {
            var other = await Fail(repo, context, _t0);
            await SetWorkflowStatus(context, other, status);
        }

        var all = await repo.GetFailureGroups(Ns, null, null, 100, 20, TestContext.Current.CancellationToken);
        var window = await repo.GetFailureGroups(
            Ns,
            failedFrom: _t0.AddMinutes(10),
            failedBefore: _t0.AddMinutes(20),
            100,
            20,
            TestContext.Current.CancellationToken
        );

        Assert.Equal(3, Assert.Single(all).Count);
        var inWindow = Assert.Single(window);
        Assert.Equal(1, inWindow.Count);
        Assert.Equal(_t0.AddMinutes(10), inWindow.FirstFailedAt);
    }

    [Fact]
    public async Task GetFailureGroups_StepThatRecordedNoError_IsAGroupWithoutStatusTypeOrMessage()
    {
        await using var context = fixture.CreateDbContext();
        var repo = fixture.CreateRepository();
        var workflow = await Fail(repo, context, _t0);
        await context.Database.ExecuteSqlAsync(
            $"UPDATE engine.steps SET error_history = 'null'::jsonb WHERE job_id = {workflow.DatabaseId}",
            TestContext.Current.CancellationToken
        );

        var group = Assert.Single(
            await repo.GetFailureGroups(Ns, null, null, 100, 20, TestContext.Current.CancellationToken)
        );

        Assert.Equal(Step, group.StepOperationId);
        Assert.Null(group.HttpStatusCode);
        Assert.Null(group.ErrorType);
        Assert.Null(group.SampleMessage);
        Assert.Equal("", Assert.Single(group.Variants).NormalizedMessage);
    }

    [Fact]
    public async Task GetFailureGroups_ReturnsAtMostTheAskedNumberOfGroups()
    {
        await using var context = fixture.CreateDbContext();
        var repo = fixture.CreateRepository();
        await Fail(repo, context, _t0, errorType: "A");
        await Fail(repo, context, _t0, errorType: "B");
        await Fail(repo, context, _t0, errorType: "B");
        await Fail(repo, context, _t0, errorType: "C");

        var groups = await repo.GetFailureGroups(
            Ns,
            null,
            null,
            maxGroups: 1,
            maxVariants: 20,
            TestContext.Current.CancellationToken
        );

        Assert.Equal("B", Assert.Single(groups).ErrorType);
    }

    [Fact]
    public async Task ResumeFailedWorkflows_ResumesOnlyTheSelectedGroup()
    {
        await using var context = fixture.CreateDbContext();
        var repo = fixture.CreateRepository();

        var first = await Fail(repo, context, _t0);
        var second = await Fail(repo, context, _t0.AddMinutes(1));
        Workflow[] others =
        [
            await Fail(repo, context, _t0, errorType: "System.TimeoutException"),
            await Fail(repo, context, _t0, errorType: null),
            await Fail(repo, context, _t0, httpStatusCode: 503),
            await Fail(repo, context, _t0, httpStatusCode: null),
            await Fail(repo, context, _t0, step: "SendReceipt"),
            await Fail(repo, context, _t0, ns: "another-app"),
        ];
        var canceled = await Fail(repo, context, _t0);
        await SetWorkflowStatus(context, canceled, PersistentItemStatus.Canceled);

        var result = await Resume(repo, Selection());

        Assert.Equal([first.DatabaseId, second.DatabaseId], result.Resumed);
        Assert.Empty(result.CascadeResumed);
        Assert.Equal(0, result.Remaining);

        foreach (var resumed in new[] { first, second })
        {
            var reloaded = await fixture.GetWorkflow(resumed.DatabaseId);
            Assert.NotNull(reloaded);
            Assert.Equal(PersistentItemStatus.Enqueued, reloaded.Status);
            var step = Assert.Single(reloaded.Steps);
            Assert.Equal(PersistentItemStatus.Enqueued, step.Status);
            Assert.Equal(0, step.RequeueCount);
            Assert.Equal(NullReference, Assert.Single(step.ErrorHistory).ErrorType);
        }

        foreach (var other in others)
            Assert.Equal(PersistentItemStatus.Failed, (await fixture.GetWorkflow(other.DatabaseId))?.Status);
        Assert.Equal(PersistentItemStatus.Canceled, (await fixture.GetWorkflow(canceled.DatabaseId))?.Status);
    }

    [Fact]
    public async Task GetFailureGroups_SplitsOneStepByItsLabels()
    {
        await using var context = fixture.CreateDbContext();
        var repo = fixture.CreateRepository();

        await Fail(repo, context, _t0, labels: """{"stepName":"SendToArchive"}""");
        await Fail(repo, context, _t0.AddMinutes(1), labels: """{"stepName":"SendToArchive"}""");
        await Fail(repo, context, _t0.AddMinutes(2), labels: """{"stepName":"NotifyCaseworker"}""");
        await Fail(repo, context, _t0.AddMinutes(3), labels: null);
        await Fail(repo, context, _t0.AddMinutes(4), labels: "null");
        await Fail(repo, context, _t0.AddMinutes(5), labels: "{}");

        var groups = await repo.GetFailureGroups(Ns, null, null, 100, 20, TestContext.Current.CancellationToken);

        Assert.Equal(3, groups.Count);
        var unlabelled = Assert.Single(groups, group => group.StepLabels.Count == 0);
        Assert.Equal(3, unlabelled.Count);
        var archive = Assert.Single(groups, group => group.StepLabels.Values.Contains("SendToArchive"));
        Assert.Equal(2, archive.Count);
        Assert.Equal("stepName", Assert.Single(archive.StepLabels).Key);
        Assert.Single(groups, group => group.StepLabels.Values.Contains("NotifyCaseworker"));
    }

    [Fact]
    public async Task ResumeFailedWorkflows_SelectsOnlyTheStepsWithTheSameLabels()
    {
        await using var context = fixture.CreateDbContext();
        var repo = fixture.CreateRepository();
        var archive = await Fail(repo, context, _t0, labels: """{"stepName":"SendToArchive"}""");
        var notify = await Fail(repo, context, _t0, labels: """{"stepName":"NotifyCaseworker"}""");
        var more = await Fail(repo, context, _t0, labels: """{"stepName":"SendToArchive","attempt":"2"}""");
        var unlabelled = await Fail(repo, context, _t0.AddMinutes(1), labels: null);
        var jsonNull = await Fail(repo, context, _t0.AddMinutes(2), labels: "null");
        var empty = await Fail(repo, context, _t0.AddMinutes(3), labels: "{}");

        var labelled = await Resume(
            repo,
            Selection(labels: new Dictionary<string, string> { ["stepName"] = "SendToArchive" })
        );

        Assert.Equal([archive.DatabaseId], labelled.Resumed);
        Assert.Equal(PersistentItemStatus.Failed, (await fixture.GetWorkflow(notify.DatabaseId))?.Status);
        Assert.Equal(PersistentItemStatus.Failed, (await fixture.GetWorkflow(more.DatabaseId))?.Status);

        var withoutLabels = await Resume(repo, Selection());

        Assert.Equal([unlabelled.DatabaseId, jsonNull.DatabaseId, empty.DatabaseId], withoutLabels.Resumed);
    }

    [Fact]
    public async Task ResumeFailedWorkflows_NullStatusAndType_SelectTheFailuresThatRecordedNone()
    {
        await using var context = fixture.CreateDbContext();
        var repo = fixture.CreateRepository();
        var untyped = await Fail(repo, context, _t0, httpStatusCode: null, errorType: null);
        var typed = await Fail(repo, context, _t0);

        var result = await Resume(repo, Selection(httpStatusCode: null, errorType: null));

        Assert.Equal([untyped.DatabaseId], result.Resumed);
        Assert.Equal(PersistentItemStatus.Failed, (await fixture.GetWorkflow(typed.DatabaseId))?.Status);
    }

    [Fact]
    public async Task ResumeFailedWorkflows_Limit_TakesTheOldestFailuresAndCountsTheRest()
    {
        await using var context = fixture.CreateDbContext();
        var repo = fixture.CreateRepository();
        var newest = await Fail(repo, context, _t0.AddMinutes(2));
        var oldest = await Fail(repo, context, _t0);
        var middle = await Fail(repo, context, _t0.AddMinutes(1));

        var firstBatch = await Resume(repo, Selection(), limit: 2);
        var secondBatch = await Resume(repo, Selection(), limit: 2);

        Assert.Equal([oldest.DatabaseId, middle.DatabaseId], firstBatch.Resumed);
        Assert.Equal(1, firstBatch.Remaining);
        Assert.Equal([newest.DatabaseId], secondBatch.Resumed);
        Assert.Equal(0, secondBatch.Remaining);
    }

    [Fact]
    public async Task ResumeFailedWorkflows_Window_LeavesFailuresOutsideIt()
    {
        await using var context = fixture.CreateDbContext();
        var repo = fixture.CreateRepository();
        var before = await Fail(repo, context, _t0);
        var inside = await Fail(repo, context, _t0.AddMinutes(10));
        var atCutoff = await Fail(repo, context, _t0.AddMinutes(20));

        var result = await Resume(repo, Selection(failedFrom: _t0.AddMinutes(10), failedBefore: _t0.AddMinutes(20)));

        Assert.Equal([inside.DatabaseId], result.Resumed);
        Assert.Equal(PersistentItemStatus.Failed, (await fixture.GetWorkflow(before.DatabaseId))?.Status);
        Assert.Equal(PersistentItemStatus.Failed, (await fixture.GetWorkflow(atCutoff.DatabaseId))?.Status);
    }

    [Fact]
    public async Task ResumeFailedWorkflows_WorkflowThatFailsAgain_IsNotSelectedByTheSameRequest()
    {
        await using var context = fixture.CreateDbContext();
        var repo = fixture.CreateRepository();
        var workflow = await Fail(repo, context, _t0);
        var selection = Selection(failedBefore: _t0.AddHours(1));

        var first = await Resume(repo, selection);
        await MarkFailed(context, workflow, _resumedAt.AddMinutes(5), Step, 500, NullReference, "again");
        var second = await Resume(repo, selection);

        Assert.Equal([workflow.DatabaseId], first.Resumed);
        Assert.Empty(second.Resumed);
        Assert.Equal(0, second.Remaining);
        Assert.Null(second.LastReleaseAt);
    }

    [Fact]
    public async Task ResumeFailedWorkflows_MessageContains_NarrowsTheGroup()
    {
        await using var context = fixture.CreateDbContext();
        var repo = fixture.CreateRepository();
        var inFormatter = await Fail(repo, context, _t0, message: "at PdfFormatter.Format() line 12");
        var elsewhere = await Fail(repo, context, _t0, message: "at SigneeList.Load() line 40");

        var result = await Resume(repo, Selection(messageContains: "PdfFormatter"));

        Assert.Equal([inFormatter.DatabaseId], result.Resumed);
        Assert.Equal(0, result.Remaining);
        Assert.Equal(PersistentItemStatus.Failed, (await fixture.GetWorkflow(elsewhere.DatabaseId))?.Status);
    }

    [Fact]
    public async Task GetFailureGroups_SplitsAGroupIntoItsMessageVariants_LargestFirst()
    {
        await using var context = fixture.CreateDbContext();
        var repo = fixture.CreateRepository();
        static string ArchiveDown(int party) =>
            $"Archive answered 503 for instance {party}/{Guid.NewGuid()}, "
            + $"trace 00-{Guid.NewGuid():N}-{Guid.NewGuid().ToString("N")[..16]}-01";

        await Fail(repo, context, _t0, message: ArchiveDown(50012345));
        await Fail(repo, context, _t0.AddMinutes(1), message: ArchiveDown(50067890));
        var newestArchiveDown = await Fail(repo, context, _t0.AddMinutes(2), message: ArchiveDown(51000001));
        await Fail(repo, context, _t0.AddMinutes(3), message: "Signee list is empty");
        var newest = await Fail(repo, context, _t0.AddMinutes(4), message: "Signee list is empty");
        await Fail(repo, context, _t0.AddMinutes(5), errorType: "System.TimeoutException");

        var groups = await repo.GetFailureGroups(Ns, null, null, 100, 20, TestContext.Current.CancellationToken);

        var group = groups[0];
        Assert.Equal(5, group.Count);
        Assert.Equal(newest.DatabaseId, group.SampleWorkflowId);
        Assert.Equal(2, group.VariantCount);
        Assert.Equal(group.Count, group.Variants.Sum(variant => variant.Count));

        var archiveDown = group.Variants[0];
        Assert.Equal("Archive answered 503 for instance */*, trace *", archiveDown.NormalizedMessage);
        Assert.Equal(3, archiveDown.Count);
        Assert.Equal(_t0, archiveDown.FirstFailedAt);
        Assert.Equal(_t0.AddMinutes(2), archiveDown.LastFailedAt);
        Assert.Equal(newestArchiveDown.DatabaseId, archiveDown.SampleWorkflowId);
        Assert.Equal(newestArchiveDown.CollectionKey, archiveDown.SampleCollectionKey);

        var emptyList = group.Variants[1];
        Assert.Equal("Signee list is empty", emptyList.NormalizedMessage);
        Assert.Equal(2, emptyList.Count);

        var otherGroup = groups[1];
        Assert.Equal(1, otherGroup.VariantCount);
        Assert.Equal("boom", Assert.Single(otherGroup.Variants).NormalizedMessage);
    }

    [Theory]
    [InlineData("Instance 50012345/3a0e0f6e-4b1d-4a2a-9d31-6f8e2b7c1d55 not found", "Instance */* not found")]
    [InlineData(
        """{"title":"NullReferenceException","traceId":"00-0af7651916cd43dd8448eb211c80319c-b7ad6b7169203331-01"}""",
        """{"title":"NullReferenceException","traceId":"*"}"""
    )]
    [InlineData("Timed out at 2026-11-30T10:00:05.1234567+01:00 after 3 tries", "Timed out at * after 3 tries")]
    [InlineData("Lock held since 2026-11-30 10:00:05Z", "Lock held since *")]
    [InlineData("Blob 0AF7651916CD43DD8448EB211C80319C is gone", "Blob * is gone")]
    [InlineData("Storage answered 409 for element 12 of Task_1", "Storage answered 409 for element 12 of Task_1")]
    [InlineData("Faded cafe facade", "Faded cafe facade")]
    public async Task GetFailureGroups_NormalizedMessage_ReplacesOnlyWhatDiffersPerFailure(
        string message,
        string expected
    )
    {
        await using var context = fixture.CreateDbContext();
        var repo = fixture.CreateRepository();
        await Fail(repo, context, _t0, message: message);

        var group = Assert.Single(
            await repo.GetFailureGroups(Ns, null, null, 100, 20, TestContext.Current.CancellationToken)
        );

        Assert.Equal(expected, Assert.Single(group.Variants).NormalizedMessage);
    }

    [Fact]
    public async Task GetFailureGroups_NormalizedMessage_IsCutToItsLongestLength()
    {
        await using var context = fixture.CreateDbContext();
        var repo = fixture.CreateRepository();
        var start = new string('x', ResumeFailedWorkflowsRequest.MaxNormalizedMessageLength);
        var first = await Fail(repo, context, _t0, message: start + " one ending");
        var second = await Fail(repo, context, _t0.AddMinutes(1), message: start + " another ending");

        var group = Assert.Single(
            await repo.GetFailureGroups(Ns, null, null, 100, 20, TestContext.Current.CancellationToken)
        );
        var variant = Assert.Single(group.Variants);
        var result = await Resume(repo, Selection(normalizedMessage: variant.NormalizedMessage));

        Assert.Equal(start, variant.NormalizedMessage);
        Assert.Equal(2, variant.Count);
        Assert.Equal([first.DatabaseId, second.DatabaseId], result.Resumed);
    }

    [Fact]
    public async Task GetFailureGroups_ReturnsAtMostTheAskedNumberOfVariants_AndCountsThemAll()
    {
        await using var context = fixture.CreateDbContext();
        var repo = fixture.CreateRepository();
        await Fail(repo, context, _t0, message: "rare");
        await Fail(repo, context, _t0, message: "common");
        await Fail(repo, context, _t0, message: "common");
        await Fail(repo, context, _t0, message: "most common");
        await Fail(repo, context, _t0, message: "most common");
        await Fail(repo, context, _t0, message: "most common");

        var group = Assert.Single(
            await repo.GetFailureGroups(Ns, null, null, 100, maxVariants: 2, TestContext.Current.CancellationToken)
        );

        Assert.Equal(6, group.Count);
        Assert.Equal(3, group.VariantCount);
        Assert.Equal(["most common", "common"], group.Variants.Select(variant => variant.NormalizedMessage));
    }

    [Fact]
    public async Task ResumeFailedWorkflows_NormalizedMessage_ResumesExactlyTheVariantTheListCounted()
    {
        await using var context = fixture.CreateDbContext();
        var repo = fixture.CreateRepository();
        var first = await Fail(repo, context, _t0, message: $"Archive down for {Guid.NewGuid()}");
        var second = await Fail(repo, context, _t0.AddMinutes(1), message: $"Archive down for {Guid.NewGuid()}");
        var otherCause = await Fail(repo, context, _t0.AddMinutes(2), message: "Signee list is empty");
        var otherGroup = await Fail(
            repo,
            context,
            _t0.AddMinutes(3),
            message: $"Archive down for {Guid.NewGuid()}",
            errorType: "System.TimeoutException"
        );

        var groups = await repo.GetFailureGroups(Ns, null, null, 100, 20, TestContext.Current.CancellationToken);
        var variant = groups[0].Variants[0];
        var result = await Resume(repo, Selection(normalizedMessage: variant.NormalizedMessage));

        Assert.Equal(2, variant.Count);
        Assert.Equal([first.DatabaseId, second.DatabaseId], result.Resumed);
        Assert.Equal(0, result.Remaining);
        Assert.Equal(PersistentItemStatus.Failed, (await fixture.GetWorkflow(otherCause.DatabaseId))?.Status);
        Assert.Equal(PersistentItemStatus.Failed, (await fixture.GetWorkflow(otherGroup.DatabaseId))?.Status);
    }

    [Fact]
    public async Task ResumeFailedWorkflows_EmptyNormalizedMessage_SelectsTheFailuresWithoutAMessage()
    {
        await using var context = fixture.CreateDbContext();
        var repo = fixture.CreateRepository();
        var withMessage = await Fail(repo, context, _t0, httpStatusCode: null, errorType: null);
        var withoutMessage = await Fail(repo, context, _t0.AddMinutes(1));
        await context.Database.ExecuteSqlAsync(
            $"UPDATE engine.steps SET error_history = 'null'::jsonb WHERE job_id = {withoutMessage.DatabaseId}",
            TestContext.Current.CancellationToken
        );

        var result = await Resume(repo, Selection(httpStatusCode: null, errorType: null, normalizedMessage: ""));

        Assert.Equal([withoutMessage.DatabaseId], result.Resumed);
        Assert.Equal(PersistentItemStatus.Failed, (await fixture.GetWorkflow(withMessage.DatabaseId))?.Status);
    }

    [Fact]
    public async Task ResumeFailedWorkflows_Paced_ReleasesEachWorkflowAnIntervalAfterTheOneBefore()
    {
        await using var context = fixture.CreateDbContext();
        var repo = fixture.CreateRepository();
        var first = await Fail(repo, context, _t0);
        var second = await Fail(repo, context, _t0.AddMinutes(1));
        var third = await Fail(repo, context, _t0.AddMinutes(2));
        var releaseFrom = _resumedAt.AddMinutes(30);

        var result = await repo.ResumeFailedWorkflows(
            Ns,
            Selection(),
            limit: 10,
            _resumedAt,
            releaseFrom,
            releaseInterval: TimeSpan.FromSeconds(20),
            TestContext.Current.CancellationToken
        );

        Assert.Equal([first.DatabaseId, second.DatabaseId, third.DatabaseId], result.Resumed);
        Assert.Equal(releaseFrom.AddSeconds(40), result.LastReleaseAt);
        Assert.Equal(releaseFrom, (await fixture.GetWorkflow(first.DatabaseId))?.BackoffUntil);
        Assert.Equal(releaseFrom.AddSeconds(20), (await fixture.GetWorkflow(second.DatabaseId))?.BackoffUntil);
        Assert.Equal(releaseFrom.AddSeconds(40), (await fixture.GetWorkflow(third.DatabaseId))?.BackoffUntil);
        Assert.Equal(_resumedAt, await ResumedAt(context, third));
    }

    [Fact]
    public async Task ResumeFailedWorkflows_Unpaced_QueuesBehindNewWork()
    {
        await using var context = fixture.CreateDbContext();
        var repo = fixture.CreateRepository();
        var old = await Fail(repo, context, _t0);
        var due = DateTimeOffset.UtcNow.AddMinutes(-1);

        var result = await repo.ResumeFailedWorkflows(
            Ns,
            Selection(failedBefore: due),
            limit: 10,
            resumedAt: due,
            releaseFrom: due,
            releaseInterval: TimeSpan.Zero,
            TestContext.Current.CancellationToken
        );
        var fresh = await WorkflowTestHelper.InsertAndSetStatus(repo, context, PersistentItemStatus.Enqueued, ns: Ns);

        Assert.Equal([old.DatabaseId], result.Resumed);
        Assert.Equal(due, result.LastReleaseAt);
        var fetchedFirst = Assert.Single(await repo.FetchAndLockWorkflows(1, TestContext.Current.CancellationToken));
        var fetchedNext = Assert.Single(await repo.FetchAndLockWorkflows(1, TestContext.Current.CancellationToken));
        Assert.Equal(fresh.DatabaseId, fetchedFirst.DatabaseId);
        Assert.Equal(old.DatabaseId, fetchedNext.DatabaseId);
    }

    [Fact]
    public async Task ResumeFailedWorkflows_ResumesTheDependentsLeftInDependencyFailed()
    {
        await using var context = fixture.CreateDbContext();
        var repo = fixture.CreateRepository();
        var failed = await Fail(repo, context, _t0);
        var dependent = await WorkflowTestHelper.InsertAndSetStatus(
            repo,
            context,
            PersistentItemStatus.DependencyFailed,
            ns: Ns,
            dependencies: [failed.DatabaseId]
        );
        var unrelated = await WorkflowTestHelper.InsertAndSetStatus(
            repo,
            context,
            PersistentItemStatus.DependencyFailed,
            ns: Ns
        );

        var result = await Resume(repo, Selection());

        Assert.Equal([failed.DatabaseId], result.Resumed);
        Assert.Equal([dependent.DatabaseId], result.CascadeResumed);
        var reloaded = await fixture.GetWorkflow(dependent.DatabaseId);
        Assert.Equal(PersistentItemStatus.Enqueued, reloaded?.Status);
        Assert.Equal(_resumedAt, reloaded?.BackoffUntil);
        Assert.Equal(_resumedAt, await ResumedAt(context, dependent));
        Assert.Equal(PersistentItemStatus.DependencyFailed, (await fixture.GetWorkflow(unrelated.DatabaseId))?.Status);
    }

    [Fact]
    public async Task ResumeFailedWorkflows_Dependent_QueuesBehindNewWorkWhenWhatItDependsOnHasFinished()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var context = fixture.CreateDbContext();
        var repo = fixture.CreateRepository();
        var failed = await Fail(repo, context, _t0);
        var dependent = await WorkflowTestHelper.InsertAndSetStatus(
            repo,
            context,
            PersistentItemStatus.DependencyFailed,
            ns: Ns,
            dependencies: [failed.DatabaseId]
        );
        await context.Database.ExecuteSqlAsync(
            $"UPDATE engine.workflows SET created_at = {_t0} WHERE id = {dependent.DatabaseId}",
            ct
        );

        var result = await Resume(repo, Selection());
        var fresh = await WorkflowTestHelper.InsertAndSetStatus(repo, context, PersistentItemStatus.Enqueued, ns: Ns);
        await context.Database.ExecuteSqlAsync(
            $"UPDATE engine.steps SET status = {(int)PersistentItemStatus.Completed} WHERE job_id = {failed.DatabaseId}",
            ct
        );
        await SetWorkflowStatus(context, failed, PersistentItemStatus.Completed);

        Assert.Equal([dependent.DatabaseId], result.CascadeResumed);
        var fetchedFirst = Assert.Single(await repo.FetchAndLockWorkflows(1, ct));
        var fetchedNext = Assert.Single(await repo.FetchAndLockWorkflows(1, ct));
        Assert.Equal(fresh.DatabaseId, fetchedFirst.DatabaseId);
        Assert.Equal(dependent.DatabaseId, fetchedNext.DatabaseId);
    }

    [Fact]
    public async Task ResumeFailedWorkflows_InstantsGivenWithAnOffset_AreTheSameInstants()
    {
        await using var context = fixture.CreateDbContext();
        var repo = fixture.CreateRepository();
        var failed = await Fail(repo, context, _t0);
        var oslo = TimeSpan.FromHours(1);
        var releaseFrom = _resumedAt.AddMinutes(5);

        var result = await repo.ResumeFailedWorkflows(
            Ns,
            Selection(failedFrom: _t0.AddMinutes(-1).ToOffset(oslo), failedBefore: _t0.AddHours(1).ToOffset(oslo)),
            limit: 10,
            _resumedAt.ToOffset(oslo),
            releaseFrom.ToOffset(oslo),
            releaseInterval: TimeSpan.FromSeconds(20),
            TestContext.Current.CancellationToken
        );

        Assert.Equal([failed.DatabaseId], result.Resumed);
        Assert.Equal(releaseFrom, result.LastReleaseAt);
        Assert.Equal(_resumedAt, await ResumedAt(context, failed));
    }

    [Fact]
    public async Task ResumeFailedWorkflows_NotificationThatCannotBeSent_ResumesNothing()
    {
        var ct = TestContext.Current.CancellationToken;

        // A full notification queue stays full, so this runs against a database of its own.
        await using var database = new PostgresFixture();
        await database.InitializeAsync();
        await using var context = database.CreateDbContext();
        var repo = database.CreateRepository(
            Options.Create(
                database.Settings with
                {
                    DatabaseRetryStrategy = RetryStrategy.Constant(TimeSpan.FromMilliseconds(10), maxRetries: 2),
                }
            )
        );
        await Fail(repo, context, _t0);
        await Fail(repo, context, _t0.AddMinutes(1));

        // A listener inside a transaction does not read its notifications, so the queue fills up behind it and
        // the database refuses the next one.
        await using var listener = new NpgsqlConnection(database.ConnectionString);
        await listener.OpenAsync(ct);
        await using (var listen = new NpgsqlCommand("LISTEN status_changed", listener))
            await listen.ExecuteNonQueryAsync(ct);
        await using var held = await listener.BeginTransactionAsync(ct);
        await using (var read = new NpgsqlCommand("SELECT 1", listener, held))
            await read.ExecuteNonQueryAsync(ct);
        await FillNotificationQueue(database.ConnectionString, ct);

        var refusal = await Assert.ThrowsAsync<PostgresException>(() => Resume(repo, Selection(), limit: 1));

        Assert.Equal(PostgresErrorCodes.ProgramLimitExceeded, refusal.SqlState);
        Assert.Equal(0, await context.Workflows.CountAsync(w => w.ResumedAt != null, ct));
        Assert.Equal(2, await context.Workflows.CountAsync(w => w.Status == PersistentItemStatus.Failed, ct));
    }

    private static async Task FillNotificationQueue(string connectionString, CancellationToken cancellationToken)
    {
        await using var writer = new NpgsqlConnection(connectionString);
        await writer.OpenAsync(cancellationToken);

        // Large notifications fill the queue's pages, and small ones the room left in the last page.
        await using var large = new NpgsqlCommand("SELECT pg_notify('status_changed', repeat('x', 7900))", writer);
        await using var small = new NpgsqlCommand("NOTIFY status_changed", writer);
        foreach (var notify in new[] { large, small })
        {
            var isFull = false;
            for (var sent = 0; sent < 4096 && !isFull; sent++)
            {
                try
                {
                    await notify.ExecuteNonQueryAsync(cancellationToken);
                }
                catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.ProgramLimitExceeded)
                {
                    isFull = true;
                }
            }

            Assert.True(isFull, "The notification queue should be full.");
        }
    }

    private static WorkflowFailureSelection Selection(
        string step = Step,
        int? httpStatusCode = 500,
        string? errorType = NullReference,
        string? messageContains = null,
        DateTimeOffset? failedFrom = null,
        DateTimeOffset? failedBefore = null,
        Dictionary<string, string>? labels = null,
        string? normalizedMessage = null
    ) =>
        new(
            step,
            labels ?? [],
            httpStatusCode,
            errorType,
            messageContains,
            normalizedMessage,
            failedFrom,
            failedBefore ?? _t0.AddHours(1)
        );

    private static Task<BulkResumeResult> Resume(
        EngineRepository repo,
        WorkflowFailureSelection selection,
        int limit = 10
    ) =>
        repo.ResumeFailedWorkflows(
            Ns,
            selection,
            limit,
            _resumedAt,
            releaseFrom: _resumedAt,
            releaseInterval: TimeSpan.Zero,
            TestContext.Current.CancellationToken
        );

    /// <summary>
    /// A workflow that failed at <paramref name="failedAt"/> on its one step, with one error in its history.
    /// <paramref name="labels"/> is the JSON the step's labels are set to, or <c>null</c> for SQL NULL.
    /// </summary>
    private static async Task<Workflow> Fail(
        IEngineRepository repo,
        EngineDbContext context,
        DateTimeOffset failedAt,
        string step = Step,
        int? httpStatusCode = 500,
        string? errorType = NullReference,
        string message = "boom",
        string ns = Ns,
        string? labels = null
    )
    {
        var workflow = await WorkflowTestHelper.InsertAndSetStatus(repo, context, PersistentItemStatus.Failed, ns: ns);
        await MarkFailed(context, workflow, failedAt, step, httpStatusCode, errorType, message);
        await SetStepLabels(context, workflow, labels);
        return workflow;
    }

    private static Task<int> SetStepLabels(EngineDbContext context, Workflow workflow, string? labels) =>
        context.Database.ExecuteSqlAsync(
            $"UPDATE engine.steps SET labels = {labels}::jsonb WHERE job_id = {workflow.DatabaseId}",
            TestContext.Current.CancellationToken
        );

    private static async Task MarkFailed(
        EngineDbContext context,
        Workflow workflow,
        DateTimeOffset failedAt,
        string step,
        int? httpStatusCode,
        string? errorType,
        string message
    )
    {
        var history = JsonSerializer.Serialize(
            new[] { new ErrorEntry(failedAt, message, httpStatusCode, WasRetryable: false, errorType) },
            JsonOptions.Default
        );
        var failed = (int)PersistentItemStatus.Failed;
        await context.Database.ExecuteSqlAsync(
            $"""
            UPDATE engine.steps
            SET status = {failed}, operation_id = {step}, requeue_count = 3, error_history = {history}::jsonb
            WHERE job_id = {workflow.DatabaseId}
            """,
            TestContext.Current.CancellationToken
        );
        await context.Database.ExecuteSqlAsync(
            $"UPDATE engine.workflows SET status = {failed}, backoff_until = NULL, updated_at = {failedAt} WHERE id = {workflow.DatabaseId}",
            TestContext.Current.CancellationToken
        );
    }

    private static Task<int> SetWorkflowStatus(
        EngineDbContext context,
        Workflow workflow,
        PersistentItemStatus status
    ) =>
        context.Database.ExecuteSqlAsync(
            $"UPDATE engine.workflows SET status = {(int)status} WHERE id = {workflow.DatabaseId}",
            TestContext.Current.CancellationToken
        );

    private static Task<DateTimeOffset?> ResumedAt(EngineDbContext context, Workflow workflow) =>
        context
            .Workflows.AsNoTracking()
            .Where(w => w.Id == workflow.DatabaseId)
            .Select(w => w.ResumedAt)
            .SingleAsync(TestContext.Current.CancellationToken);
}
