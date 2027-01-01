using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Time.Testing;
using WorkflowEngine.Data;
using WorkflowEngine.Data.Constants;
using WorkflowEngine.Data.Context;
using WorkflowEngine.Data.Repository;
using WorkflowEngine.Models;
using WorkflowEngine.Repository.Tests.Fixtures;

namespace WorkflowEngine.Repository.Tests;

[Collection(PostgresCollection.Name)]
public sealed class WorkflowCollectionTests(PostgresFixture fixture) : IAsyncLifetime
{
    public async ValueTask InitializeAsync() => await fixture.Reset();

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    #region Helpers

    private static WorkflowRequest CreateWorkflowRequest(
        string? @ref = null,
        IEnumerable<WorkflowRef>? dependsOn = null,
        bool dependsOnHeads = true,
        bool? isHead = null
    ) =>
        new()
        {
            Ref = @ref,
            OperationId = $"op-{@ref ?? Guid.NewGuid().ToString("N")[..8]}",
            Steps =
            [
                new StepRequest
                {
                    OperationId = "step",
                    Command = new CommandDefinition { Type = "app" },
                },
            ],
            DependsOn = dependsOn,
            DependsOnHeads = dependsOnHeads,
            IsHead = isHead,
        };

    private static async Task<BatchEnqueueResult[]> EnqueueWithCollection(
        EngineRepository repository,
        string collectionKey,
        IReadOnlyList<WorkflowRequest> workflows,
        string ns = "test-ns",
        string? idempotencyKey = null,
        Dictionary<string, string>? labels = null,
        DateTimeOffset? createdAt = null
    )
    {
        var request = new WorkflowEnqueueRequest { Workflows = workflows, Labels = labels };

        var metadata = new WorkflowRequestMetadata(
            ns,
            idempotencyKey ?? Guid.NewGuid().ToString("N"),
            collectionKey,
            createdAt ?? DateTimeOffset.UtcNow,
            null
        );
        var buffered = new BufferedEnqueueRequest(
            request,
            metadata,
            Guid.NewGuid().ToByteArray(),
            new TaskCompletionSource<WorkflowEnqueueOutcome>(TaskCreationOptions.RunContinuationsAsynchronously)
        );

        return await repository.BatchEnqueueWorkflows([buffered], TestContext.Current.CancellationToken);
    }

    /// <summary>
    /// Fails the workflow with the given operation id on its step, as a worker that got a last error would.
    /// </summary>
    private static async Task FailWorkflow(
        EngineDbContext context,
        string workflowOperationId,
        DateTimeOffset failedAt,
        string message,
        string? stepLabels = null
    )
    {
        var failed = (int)PersistentItemStatus.Failed;
        var history = JsonSerializer.Serialize(
            new[] { new ErrorEntry(failedAt, message, 503, WasRetryable: false, "System.TimeoutException") },
            JsonOptions.Default
        );
        await context.Database.ExecuteSqlAsync(
            $"""
            UPDATE engine.steps s
            SET status = {failed}, error_history = {history}::jsonb, labels = {stepLabels}::jsonb
            FROM engine.workflows w
            WHERE s.job_id = w.id AND w.operation_id = {workflowOperationId}
            """,
            TestContext.Current.CancellationToken
        );
        await context.Database.ExecuteSqlAsync(
            $"UPDATE engine.workflows SET status = {failed}, updated_at = {failedAt} WHERE operation_id = {workflowOperationId}",
            TestContext.Current.CancellationToken
        );
    }

    #endregion

    [Fact]
    public async Task Enqueue_WithCollectionKey_CreatesCollection()
    {
        // Arrange
        var repo = fixture.CreateRepository();
        var wf = CreateWorkflowRequest("a");

        // Act
        await EnqueueWithCollection(repo, "my-collection", [wf]);

        // Assert
        var collections = (
            await repo.GetCollections(
                "test-ns",
                pageSize: 100,
                cancellationToken: TestContext.Current.CancellationToken
            )
        ).Collections;
        var collection = Assert.Single(collections);
        Assert.Equal("my-collection", collection.Key);
        Assert.Single(collection.Heads);
    }

    [Fact]
    public async Task GetCollection_IncludesHeadWorkflowLabels()
    {
        // The collection detail exposes each head's labels so a consumer can identify a head by an
        // application-specific label (e.g. a target task) without a second per-workflow lookup.
        var repo = fixture.CreateRepository();
        var wf = CreateWorkflowRequest("a");
        var labels = new Dictionary<string, string> { ["processNextTargetTask"] = "Task_2" };

        await EnqueueWithCollection(repo, "labeled-collection", [wf], labels: labels);

        var collection = await repo.GetCollection(
            "labeled-collection",
            "test-ns",
            TestContext.Current.CancellationToken
        );

        Assert.NotNull(collection);
        var head = Assert.Single(collection.Heads);
        Assert.NotNull(head.Labels);
        Assert.Equal("Task_2", head.Labels["processNextTargetTask"]);
    }

    [Fact]
    public async Task GetCollection_IncludesHeadStepProgress()
    {
        // The collection detail exposes each head's step progress (completed / total) so a consumer
        // can show how far an executing head has come without a second per-workflow lookup.
        var repo = fixture.CreateRepository();
        var wf = CreateWorkflowRequest("a");
        wf = wf with
        {
            Steps =
            [
                new StepRequest
                {
                    OperationId = "step-1",
                    Command = new CommandDefinition { Type = "app" },
                },
                new StepRequest
                {
                    OperationId = "step-2",
                    Command = new CommandDefinition { Type = "app" },
                },
                new StepRequest
                {
                    OperationId = "step-3",
                    Command = new CommandDefinition { Type = "app" },
                },
            ],
        };

        var results = await EnqueueWithCollection(repo, "progress-collection", [wf]);
        var workflowId = Assert.Single(Assert.Single(results).WorkflowIds!);

        var before = await repo.GetCollection("progress-collection", "test-ns", TestContext.Current.CancellationToken);
        Assert.NotNull(before);
        var headBefore = Assert.Single(before.Heads);
        Assert.Equal(0, headBefore.StepsCompleted);
        Assert.Equal(3, headBefore.StepsTotal);

        var workflow = await repo.GetWorkflow(workflowId, "test-ns", TestContext.Current.CancellationToken);
        Assert.NotNull(workflow);
        var firstStep = workflow.Steps.OrderBy(s => s.ProcessingOrder).First();
        firstStep.Status = PersistentItemStatus.Completed;
        await repo.UpdateStep(firstStep, cancellationToken: TestContext.Current.CancellationToken);

        var after = await repo.GetCollection("progress-collection", "test-ns", TestContext.Current.CancellationToken);
        Assert.NotNull(after);
        var headAfter = Assert.Single(after.Heads);
        Assert.Equal(1, headAfter.StepsCompleted);
        Assert.Equal(3, headAfter.StepsTotal);
    }

    [Fact]
    public async Task GetCollection_IncludesHeadResumedAt()
    {
        // Resume reruns the head in place and keeps its creation time, so the collection detail
        // reports the resume time for consumers that time the current run.
        var repo = fixture.CreateRepository();
        var results = await EnqueueWithCollection(repo, "resumed-at-collection", [CreateWorkflowRequest("a")]);
        var workflowId = Assert.Single(Assert.Single(results).WorkflowIds!);

        var fresh = await repo.GetCollection("resumed-at-collection", "test-ns", TestContext.Current.CancellationToken);
        Assert.NotNull(fresh);
        var freshHead = Assert.Single(fresh.Heads);
        Assert.Null(freshHead.ResumedAt);

        var workflow = await repo.GetWorkflow(workflowId, "test-ns", TestContext.Current.CancellationToken);
        Assert.NotNull(workflow);
        workflow.Status = PersistentItemStatus.Failed;
        await repo.UpdateWorkflow(workflow, cancellationToken: TestContext.Current.CancellationToken);

        var resumedAt = new DateTimeOffset(2026, 9, 24, 12, 0, 0, TimeSpan.Zero);
        await repo.ResumeWorkflow(
            workflowId,
            "test-ns",
            resumedAt,
            cascade: false,
            TestContext.Current.CancellationToken
        );

        var after = await repo.GetCollection("resumed-at-collection", "test-ns", TestContext.Current.CancellationToken);
        Assert.NotNull(after);
        var head = Assert.Single(after.Heads);
        Assert.Equal(resumedAt, head.ResumedAt);
        Assert.Equal(freshHead.CreatedAt, head.CreatedAt);
    }

    [Fact]
    public async Task GetCollection_IncludesCurrentStepFailedAttempts()
    {
        // A consumer escalates its waiting message on failed attempts, so the count must be the
        // current step's own: a completed step's leftover retries must not leak into it.
        var repo = fixture.CreateRepository();
        var wf = CreateWorkflowRequest("a") with
        {
            Steps =
            [
                new StepRequest
                {
                    OperationId = "step-1",
                    Command = new CommandDefinition { Type = "app" },
                },
                new StepRequest
                {
                    OperationId = "step-2",
                    Command = new CommandDefinition { Type = "app" },
                },
            ],
        };

        var results = await EnqueueWithCollection(repo, "failed-attempts-collection", [wf]);
        var workflowId = Assert.Single(Assert.Single(results).WorkflowIds!);

        var fresh = await repo.GetCollection(
            "failed-attempts-collection",
            "test-ns",
            TestContext.Current.CancellationToken
        );
        Assert.NotNull(fresh);
        Assert.Equal(0, Assert.Single(fresh.Heads).FailedAttempts);
        Assert.Null(Assert.Single(fresh.Heads).FirstFailedAt);

        var firstStepFailedAt = new DateTimeOffset(2026, 10, 28, 8, 0, 0, TimeSpan.Zero);
        var secondStepFailedAt = firstStepFailedAt.AddMinutes(10);
        var workflow = await repo.GetWorkflow(workflowId, "test-ns", TestContext.Current.CancellationToken);
        Assert.NotNull(workflow);
        var steps = workflow.Steps.OrderBy(s => s.ProcessingOrder).ToList();
        steps[0].Status = PersistentItemStatus.Requeued;
        steps[0].RequeueCount = 2;
        steps[0].FirstFailedAt = firstStepFailedAt;
        await repo.UpdateStep(steps[0], cancellationToken: TestContext.Current.CancellationToken);

        var failing = await repo.GetCollection(
            "failed-attempts-collection",
            "test-ns",
            TestContext.Current.CancellationToken
        );
        Assert.NotNull(failing);
        Assert.Equal(2, Assert.Single(failing.Heads).FailedAttempts);
        Assert.Equal(firstStepFailedAt, Assert.Single(failing.Heads).FirstFailedAt);

        steps[0].Status = PersistentItemStatus.Processing;
        await repo.UpdateStep(steps[0], cancellationToken: TestContext.Current.CancellationToken);

        var retrying = await repo.GetCollection(
            "failed-attempts-collection",
            "test-ns",
            TestContext.Current.CancellationToken
        );
        Assert.NotNull(retrying);
        Assert.Equal(2, Assert.Single(retrying.Heads).FailedAttempts);
        Assert.Equal(firstStepFailedAt, Assert.Single(retrying.Heads).FirstFailedAt);

        steps[0].Status = PersistentItemStatus.Completed;
        await repo.UpdateStep(steps[0], cancellationToken: TestContext.Current.CancellationToken);
        steps[1].Status = PersistentItemStatus.Requeued;
        steps[1].RequeueCount = 1;
        steps[1].FirstFailedAt = secondStepFailedAt;
        await repo.UpdateStep(steps[1], cancellationToken: TestContext.Current.CancellationToken);

        var next = await repo.GetCollection(
            "failed-attempts-collection",
            "test-ns",
            TestContext.Current.CancellationToken
        );
        Assert.NotNull(next);
        Assert.Equal(1, Assert.Single(next.Heads).FailedAttempts);
        Assert.Equal(secondStepFailedAt, Assert.Single(next.Heads).FirstFailedAt);
    }

    [Fact]
    public async Task GetCollection_FirstFailedAt_FollowsTheWriteBack()
    {
        // The handler stamps the start of a run of failures in memory; a collection read only sees it if the
        // write-back carries it, and must see it go when a deferral resets the run.
        await using var context = fixture.CreateDbContext();
        var repo = fixture.CreateRepository();
        var results = await EnqueueWithCollection(repo, "first-failed-at-collection", [CreateWorkflowRequest("a")]);
        var workflowId = Assert.Single(Assert.Single(results).WorkflowIds!);
        var workflow = await repo.GetWorkflow(workflowId, "test-ns", TestContext.Current.CancellationToken);
        Assert.NotNull(workflow);
        var step = Assert.Single(workflow.Steps);

        var failedAt = new DateTimeOffset(2026, 10, 28, 8, 0, 0, TimeSpan.Zero);
        await WorkflowTestHelper.AssignLeaseToken(context, workflow);
        workflow.Status = PersistentItemStatus.Requeued;
        step.Status = PersistentItemStatus.Requeued;
        step.RequeueCount = 1;
        step.FirstFailedAt = failedAt;
        var failed = await repo.BatchUpdateWorkflowsAndSteps(
            [new BatchWorkflowStatusUpdate(workflow, [step])],
            TestContext.Current.CancellationToken
        );
        Assert.Equal([workflowId], failed.Accepted);

        var failing = await repo.GetCollection(
            "first-failed-at-collection",
            "test-ns",
            TestContext.Current.CancellationToken
        );
        Assert.NotNull(failing);
        Assert.Equal(failedAt, Assert.Single(failing.Heads).FirstFailedAt);
        Assert.Equal(failedAt, (await fixture.GetStep(step.DatabaseId))?.FirstFailedAt);

        // Leaving Processing cleared the lease, so the next write-back needs a fresh one, as after a fetch.
        await WorkflowTestHelper.AssignLeaseToken(context, workflow);
        workflow.Status = PersistentItemStatus.Waiting;
        step.Status = PersistentItemStatus.Waiting;
        step.RequeueCount = 0;
        step.FirstFailedAt = null;
        var deferred = await repo.BatchUpdateWorkflowsAndSteps(
            [new BatchWorkflowStatusUpdate(workflow, [step])],
            TestContext.Current.CancellationToken
        );
        Assert.Equal([workflowId], deferred.Accepted);

        var waiting = await repo.GetCollection(
            "first-failed-at-collection",
            "test-ns",
            TestContext.Current.CancellationToken
        );
        Assert.NotNull(waiting);
        Assert.Equal(0, Assert.Single(waiting.Heads).FailedAttempts);
        Assert.Null(Assert.Single(waiting.Heads).FirstFailedAt);
    }

    [Fact]
    public async Task GetCollection_IncludesHeadCreatedAtAndCurrentEngineTime()
    {
        // The collection detail exposes each head's creation time so a consumer can anchor
        // "how long has this been running" to the engine's clock without a per-workflow lookup.
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 9, 16, 12, 0, 0, TimeSpan.Zero));
        var repo = fixture.CreateRepository(clock);
        var results = await EnqueueWithCollection(
            repo,
            "created-at-collection",
            [CreateWorkflowRequest("a")],
            createdAt: clock.GetUtcNow()
        );
        var workflowId = Assert.Single(Assert.Single(results).WorkflowIds!);

        clock.Advance(TimeSpan.FromSeconds(15));
        var collection = await repo.GetCollection(
            "created-at-collection",
            "test-ns",
            TestContext.Current.CancellationToken
        );
        Assert.NotNull(collection);
        var head = Assert.Single(collection.Heads);

        var workflow = await repo.GetWorkflow(workflowId, "test-ns", TestContext.Current.CancellationToken);
        Assert.NotNull(workflow);
        Assert.Equal(workflow.CreatedAt, head.CreatedAt);
        Assert.Equal(clock.GetUtcNow(), collection.CurrentTime);
        Assert.Equal(TimeSpan.FromSeconds(15), collection.CurrentTime - head.CreatedAt);

        clock.Advance(TimeSpan.FromSeconds(5));
        var refreshed = await repo.GetCollection(
            "created-at-collection",
            "test-ns",
            TestContext.Current.CancellationToken
        );
        Assert.NotNull(refreshed);
        Assert.Equal(clock.GetUtcNow(), refreshed.CurrentTime);
        Assert.Equal(head.CreatedAt, Assert.Single(refreshed.Heads).CreatedAt);
    }

    [Fact]
    public async Task Enqueue_WithoutCollectionKey_DoesNotCreateCollection()
    {
        // Arrange
        var repo = fixture.CreateRepository();
        var (request, metadata, ns, labels) = WorkflowTestHelper.CreateRequest();

        // Act
        await using var context = fixture.CreateDbContext();
        await WorkflowTestHelper.EnqueueWorkflow(repo, context, request, metadata, ns: ns, labels: labels);

        // Assert
        var collections = (
            await repo.GetCollections(ns, pageSize: 100, cancellationToken: TestContext.Current.CancellationToken)
        ).Collections;
        Assert.Empty(collections);
    }

    [Fact]
    public async Task Enqueue_SecondBatch_RootsDependOnPreviousHeads()
    {
        // Arrange
        var repo = fixture.CreateRepository();
        var wf1 = CreateWorkflowRequest("a");

        var results1 = await EnqueueWithCollection(repo, "chain", [wf1]);
        var headId = results1[0].WorkflowIds![0];

        // Act — enqueue a second batch; root workflow should auto-depend on head
        var wf2 = CreateWorkflowRequest("b");
        var results2 = await EnqueueWithCollection(repo, "chain", [wf2]);
        var newWfId = results2[0].WorkflowIds![0];

        // Assert — verify the new workflow has a dependency on the first head
        await using var context = fixture.CreateDbContext();
        var entity = await context
            .Workflows.Include(w => w.Dependencies)
            .SingleAsync(w => w.Id == newWfId, TestContext.Current.CancellationToken);

        Assert.NotNull(entity.Dependencies);
        Assert.Contains(entity.Dependencies, d => d.Id == headId);

        // Also verify heads updated to point to the new workflow
        var collection = await repo.GetCollection("chain", "test-ns", TestContext.Current.CancellationToken);
        Assert.NotNull(collection);
        Assert.Single(collection.Heads);
        Assert.Equal(newWfId, collection.Heads[0].DatabaseId);
    }

    [Fact]
    public async Task Enqueue_DependsOnHeadsFalse_DoesNotInjectDependencies_PreservesHeads()
    {
        // Arrange
        var repo = fixture.CreateRepository();
        var wf1 = CreateWorkflowRequest("a");
        var results1 = await EnqueueWithCollection(repo, "opt-out", [wf1]);
        var headId = results1[0].WorkflowIds![0];

        // Act — enqueue with DependsOnHeads = false
        var wf2 = CreateWorkflowRequest("b", dependsOnHeads: false);
        var results2 = await EnqueueWithCollection(repo, "opt-out", [wf2]);
        var newWfId = results2[0].WorkflowIds![0];

        // Assert — no dependencies on the new workflow
        await using var context = fixture.CreateDbContext();
        var entity = await context
            .Workflows.Include(w => w.Dependencies)
            .SingleAsync(w => w.Id == newWfId, TestContext.Current.CancellationToken);

        Assert.NotNull(entity.Dependencies);
        Assert.Empty(entity.Dependencies);

        // Assert — both the original head and the new workflow are heads
        var collection = await repo.GetCollection("opt-out", "test-ns", TestContext.Current.CancellationToken);
        Assert.NotNull(collection);
        Assert.Equal(2, collection.Heads.Count);
        Assert.Contains(collection.Heads, h => h.DatabaseId == headId);
        Assert.Contains(collection.Heads, h => h.DatabaseId == newWfId);
    }

    [Fact]
    public async Task Enqueue_ExplicitDepOnHead_ConsumesOnlyThatHead()
    {
        // Arrange — create a collection with two heads (two independent workflows)
        var repo = fixture.CreateRepository();
        var wfA = CreateWorkflowRequest("a");
        var wfB = CreateWorkflowRequest("b");
        var results1 = await EnqueueWithCollection(repo, "partial-consume", [wfA, wfB]);
        var idA = results1[0].WorkflowIds![0];
        var idB = results1[0].WorkflowIds![1];

        // Act — enqueue a workflow that explicitly depends on A by DB ID, opts out of head deps
        var wfC = CreateWorkflowRequest("c", dependsOn: [WorkflowRef.FromDatabaseId(idA)], dependsOnHeads: false);
        var results2 = await EnqueueWithCollection(repo, "partial-consume", [wfC]);
        var idC = results2[0].WorkflowIds![0];

        // Assert — C has dependency on A
        await using var context = fixture.CreateDbContext();
        var entityC = await context
            .Workflows.Include(w => w.Dependencies)
            .SingleAsync(w => w.Id == idC, TestContext.Current.CancellationToken);

        Assert.NotNull(entityC.Dependencies);
        Assert.Contains(entityC.Dependencies, d => d.Id == idA);

        // Assert — heads: A consumed, B retained, C added
        var collection = await repo.GetCollection("partial-consume", "test-ns", TestContext.Current.CancellationToken);
        Assert.NotNull(collection);
        Assert.Equal(2, collection.Heads.Count);
        Assert.Contains(collection.Heads, h => h.DatabaseId == idB);
        Assert.Contains(collection.Heads, h => h.DatabaseId == idC);
        Assert.DoesNotContain(collection.Heads, h => h.DatabaseId == idA);
    }

    [Fact]
    public async Task Enqueue_ExplicitDepOnHead_WithDependsOnHeadsTrue_DoesNotDuplicateDependency()
    {
        // Arrange — create a collection with two heads (two independent workflows)
        var repo = fixture.CreateRepository();
        var wfA = CreateWorkflowRequest("a");
        var wfB = CreateWorkflowRequest("b");
        var results1 = await EnqueueWithCollection(repo, "partial-consume-default", [wfA, wfB]);
        var idA = results1[0].WorkflowIds![0];
        var idB = results1[0].WorkflowIds![1];

        // Act — enqueue a workflow that explicitly depends on A by DB ID and keeps default head deps
        var wfC = CreateWorkflowRequest("c", dependsOn: [WorkflowRef.FromDatabaseId(idA)]);
        var results2 = await EnqueueWithCollection(repo, "partial-consume-default", [wfC]);
        var idC = results2[0].WorkflowIds![0];

        // Assert — C depends on A explicitly and B via head injection, without a duplicate edge to A
        await using var context = fixture.CreateDbContext();
        var entityC = await context
            .Workflows.Include(w => w.Dependencies)
            .SingleAsync(w => w.Id == idC, TestContext.Current.CancellationToken);

        Assert.NotNull(entityC.Dependencies);
        Assert.Equal(2, entityC.Dependencies.Count);
        Assert.Contains(entityC.Dependencies, d => d.Id == idA);
        Assert.Contains(entityC.Dependencies, d => d.Id == idB);

        // Assert — both previous heads were consumed, so only C remains head
        var collection = await repo.GetCollection(
            "partial-consume-default",
            "test-ns",
            TestContext.Current.CancellationToken
        );
        Assert.NotNull(collection);
        Assert.Single(collection.Heads);
        Assert.Equal(idC, collection.Heads[0].DatabaseId);
    }

    [Fact]
    public async Task Enqueue_DAGInBatch_OnlyLeafBecomesHead()
    {
        // Arrange: A -> B within the batch; only B should be head
        var repo = fixture.CreateRepository();
        var wfA = CreateWorkflowRequest("a");
        var wfB = CreateWorkflowRequest("b", dependsOn: [WorkflowRef.FromRefString("a")]);

        // Act
        var results = await EnqueueWithCollection(repo, "dag-batch", [wfA, wfB]);
        var idB = results[0].WorkflowIds![1]; // sorted order: a, b

        // Assert
        var collection = await repo.GetCollection("dag-batch", "test-ns", TestContext.Current.CancellationToken);
        Assert.NotNull(collection);
        Assert.Single(collection.Heads);
        Assert.Equal(idB, collection.Heads[0].DatabaseId);
    }

    [Fact]
    public async Task Enqueue_IsHeadOverride_IncludesNonLeafInHeads()
    {
        // Arrange: A -> B, but A has IsHead = true
        var repo = fixture.CreateRepository();
        var wfA = CreateWorkflowRequest("a", isHead: true);
        var wfB = CreateWorkflowRequest("b", dependsOn: [WorkflowRef.FromRefString("a")]);

        // Act
        var results = await EnqueueWithCollection(repo, "head-override", [wfA, wfB]);
        var idA = results[0].WorkflowIds![0];
        var idB = results[0].WorkflowIds![1];

        // Assert — both A (explicit) and B (leaf) are heads
        var collection = await repo.GetCollection("head-override", "test-ns", TestContext.Current.CancellationToken);
        Assert.NotNull(collection);
        Assert.Equal(2, collection.Heads.Count);
        Assert.Contains(collection.Heads, h => h.DatabaseId == idA);
        Assert.Contains(collection.Heads, h => h.DatabaseId == idB);
    }

    [Fact]
    public async Task GetCollection_ReturnsNull_WhenNotFound()
    {
        // Arrange
        var repo = fixture.CreateRepository();

        // Act
        var result = await repo.GetCollection("no-such-key", "test-ns", TestContext.Current.CancellationToken);

        // Assert
        Assert.Null(result);
    }

    [Fact]
    public async Task GetCollection_ReturnsHeadStatuses()
    {
        // Arrange
        var repo = fixture.CreateRepository();
        var wf = CreateWorkflowRequest("a");
        await EnqueueWithCollection(repo, "status-check", [wf]);

        // Act
        var collection = await repo.GetCollection("status-check", "test-ns", TestContext.Current.CancellationToken);

        // Assert
        Assert.NotNull(collection);
        var head = Assert.Single(collection.Heads);
        Assert.Equal(PersistentItemStatus.Enqueued, head.Status);
    }

    [Fact]
    public async Task GetCollections_ReturnsAllInNamespace()
    {
        // Arrange
        var repo = fixture.CreateRepository();
        await EnqueueWithCollection(repo, "col-1", [CreateWorkflowRequest("a")]);
        await EnqueueWithCollection(repo, "col-2", [CreateWorkflowRequest("b")]);

        // Act
        var collections = (
            await repo.GetCollections(
                "test-ns",
                pageSize: 100,
                cancellationToken: TestContext.Current.CancellationToken
            )
        ).Collections;

        // Assert
        Assert.Equal(2, collections.Count);
        Assert.Contains(collections, c => c.Key == "col-1");
        Assert.Contains(collections, c => c.Key == "col-2");
    }

    [Fact]
    public async Task GetCollections_CollectionWithNoWorkflowsLeft_ReportsNoCountsRatherThanZeroes()
    {
        // Retention hard-deletes settled workflows but the collection row outlives them. An
        // all-zero rollup would be indistinguishable from "everything settled cleanly", so the
        // engine reports no counts at all and the caller can say "no data" instead of "healthy".
        var repo = fixture.CreateRepository();
        await EnqueueWithCollection(repo, "pruned", [CreateWorkflowRequest("a")]);

        await using (var context = fixture.CreateDbContext())
        {
            await context
                .Workflows.Where(w => w.CollectionKey == "pruned")
                .ExecuteDeleteAsync(TestContext.Current.CancellationToken);
        }

        var collections = (
            await repo.GetCollections(
                "test-ns",
                pageSize: 100,
                cancellationToken: TestContext.Current.CancellationToken
            )
        ).Collections;

        var collection = Assert.Single(collections);
        Assert.Equal("pruned", collection.Key);
        Assert.Null(collection.WorkflowCounts);
    }

    [Fact]
    public async Task GetCollections_ReportsTheNewestFailureOfEachCollection()
    {
        var failedAt = new DateTimeOffset(2026, 12, 1, 9, 0, 0, TimeSpan.Zero);
        var repo = fixture.CreateRepository();
        await EnqueueWithCollection(repo, "failing", [CreateWorkflowRequest("older")]);
        await EnqueueWithCollection(repo, "failing", [CreateWorkflowRequest("newer")]);
        await EnqueueWithCollection(repo, "healthy", [CreateWorkflowRequest("fine")]);
        await using (var context = fixture.CreateDbContext())
        {
            await FailWorkflow(context, "op-older", failedAt, "Archive answered 503");
            await FailWorkflow(
                context,
                "op-newer",
                failedAt.AddMinutes(5),
                "Registry timed out",
                stepLabels: """{"task":"Form"}"""
            );
        }

        var collections = (
            await repo.GetCollections(
                "test-ns",
                pageSize: 100,
                cancellationToken: TestContext.Current.CancellationToken
            )
        ).Collections;

        var failure = collections.Single(c => c.Key == "failing").LatestFailure;
        Assert.NotNull(failure);
        Assert.Equal(failedAt.AddMinutes(5), failure.FailedAt);
        Assert.Equal("step", failure.StepOperationId);
        Assert.Equal("Form", Assert.Single(failure.StepLabels).Value);
        Assert.Equal(503, failure.HttpStatusCode);
        Assert.Equal("System.TimeoutException", failure.ErrorType);
        Assert.Equal("Registry timed out", failure.Message);
        Assert.Null(collections.Single(c => c.Key == "healthy").LatestFailure);
    }

    [Fact]
    public async Task GetCollections_WorkflowThatLeftFailed_IsNoLongerTheLatestFailure()
    {
        // A resumed workflow keeps its failed step's error history until the step runs again. The collection
        // must not go on reporting it as failing.
        var repo = fixture.CreateRepository();
        await EnqueueWithCollection(repo, "resumed", [CreateWorkflowRequest("a")]);
        await using (var context = fixture.CreateDbContext())
        {
            await FailWorkflow(context, "op-a", DateTimeOffset.UtcNow, "Archive answered 503");
            await context
                .Workflows.Where(w => w.CollectionKey == "resumed")
                .ExecuteUpdateAsync(
                    s => s.SetProperty(w => w.Status, PersistentItemStatus.Enqueued),
                    TestContext.Current.CancellationToken
                );
        }

        var collections = (
            await repo.GetCollections(
                "test-ns",
                pageSize: 100,
                cancellationToken: TestContext.Current.CancellationToken
            )
        ).Collections;

        Assert.Null(Assert.Single(collections).LatestFailure);
    }

    [Fact]
    public async Task GetCollections_IsolatedByNamespace()
    {
        // Arrange — create collections in different namespaces
        var repo = fixture.CreateRepository();
        await EnqueueWithCollection(repo, "shared-key", [CreateWorkflowRequest("a")], ns: "ns-1");
        await EnqueueWithCollection(repo, "shared-key", [CreateWorkflowRequest("b")], ns: "ns-2");

        // Act
        var ns1Collections = (
            await repo.GetCollections("ns-1", pageSize: 100, cancellationToken: TestContext.Current.CancellationToken)
        ).Collections;
        var ns2Collections = (
            await repo.GetCollections("ns-2", pageSize: 100, cancellationToken: TestContext.Current.CancellationToken)
        ).Collections;

        // Assert — each namespace sees only its own collection
        Assert.Single(ns1Collections);
        Assert.Single(ns2Collections);
    }

    [Fact]
    public async Task Enqueue_ThreeBatches_HeadsUpdateEachTime()
    {
        // Arrange
        var repo = fixture.CreateRepository();

        // Batch 1: single workflow
        var results1 = await EnqueueWithCollection(repo, "multi", [CreateWorkflowRequest("a")]);
        var idA = results1[0].WorkflowIds![0];

        // Batch 2: depends on batch 1's head
        var results2 = await EnqueueWithCollection(repo, "multi", [CreateWorkflowRequest("b")]);
        var idB = results2[0].WorkflowIds![0];

        // Act — Batch 3: depends on batch 2's head
        var results3 = await EnqueueWithCollection(repo, "multi", [CreateWorkflowRequest("c")]);
        var idC = results3[0].WorkflowIds![0];

        // Assert — heads should be [C], and C should depend on B, B should depend on A
        var collection = await repo.GetCollection("multi", "test-ns", TestContext.Current.CancellationToken);
        Assert.NotNull(collection);
        Assert.Single(collection.Heads);
        Assert.Equal(idC, collection.Heads[0].DatabaseId);

        // Verify dependency chain: C -> B -> A
        await using var context = fixture.CreateDbContext();
        var entityC = await context
            .Workflows.Include(w => w.Dependencies)
            .SingleAsync(w => w.Id == idC, TestContext.Current.CancellationToken);
        Assert.NotNull(entityC.Dependencies);
        Assert.Contains(entityC.Dependencies, d => d.Id == idB);

        var entityB = await context
            .Workflows.Include(w => w.Dependencies)
            .SingleAsync(w => w.Id == idB, TestContext.Current.CancellationToken);
        Assert.NotNull(entityB.Dependencies);
        Assert.Contains(entityB.Dependencies, d => d.Id == idA);
    }

    [Fact]
    public async Task Enqueue_ConcurrentFirstWrites_SerializesNewCollectionRow()
    {
        // Arrange
        var repo1 = fixture.CreateRepository();
        var repo2 = fixture.CreateRepository();

        var enqueue1 = EnqueueWithCollection(repo1, "concurrent-first", [CreateWorkflowRequest("a")]);
        var enqueue2 = EnqueueWithCollection(repo2, "concurrent-first", [CreateWorkflowRequest("b")]);

        // Act
        var results = await Task.WhenAll(enqueue1, enqueue2);
        var idA = results[0][0].WorkflowIds![0];
        var idB = results[1][0].WorkflowIds![0];

        // Assert — the final collection should have exactly one head, and that head should depend on
        // the other workflow. Without seeding before FOR UPDATE, both transactions can compute from
        // empty heads and race, so the winner would have no dependency.
        var repo = fixture.CreateRepository();
        var collection = await repo.GetCollection("concurrent-first", "test-ns", TestContext.Current.CancellationToken);
        Assert.NotNull(collection);
        var head = Assert.Single(collection.Heads);

        var nonHeadId = head.DatabaseId == idA ? idB : idA;

        await using var context = fixture.CreateDbContext();
        var headEntity = await context
            .Workflows.Include(w => w.Dependencies)
            .SingleAsync(w => w.Id == head.DatabaseId, TestContext.Current.CancellationToken);

        Assert.NotNull(headEntity.Dependencies);
        Assert.Contains(headEntity.Dependencies, d => d.Id == nonHeadId);
    }

    [Fact]
    public async Task Enqueue_IsHeadFalse_SideChain_HeadsUnchanged_DependencyCreated()
    {
        // Arrange — create a collection with one head
        var repo = fixture.CreateRepository();
        var wf1 = CreateWorkflowRequest("main");
        var results1 = await EnqueueWithCollection(repo, "side-chain", [wf1]);
        var headId = results1[0].WorkflowIds![0];

        // Act — enqueue a side-chain workflow: depends on head, but invisible to collection
        var sideWf = CreateWorkflowRequest("side", dependsOnHeads: true, isHead: false);
        var results2 = await EnqueueWithCollection(repo, "side-chain", [sideWf]);
        var sideId = results2[0].WorkflowIds![0];

        // Assert — heads unchanged: only original head remains
        var collection = await repo.GetCollection("side-chain", "test-ns", TestContext.Current.CancellationToken);
        Assert.NotNull(collection);
        Assert.Single(collection.Heads);
        Assert.Equal(headId, collection.Heads[0].DatabaseId);

        // Assert — dependency edge was still created for execution ordering
        await using var context = fixture.CreateDbContext();
        var sideEntity = await context
            .Workflows.Include(w => w.Dependencies)
            .SingleAsync(w => w.Id == sideId, TestContext.Current.CancellationToken);
        Assert.NotNull(sideEntity.Dependencies);
        Assert.Contains(sideEntity.Dependencies, d => d.Id == headId);
    }

    [Fact]
    public async Task Enqueue_IsHeadDirective_PersistsVerbatimAndProjectsToStatusResponse()
    {
        // The head-visibility directive is persisted verbatim so status consumers (and telemetry)
        // can identify deliberately invisible workflows without inspecting operation ids.
        var repo = fixture.CreateRepository();
        var main = CreateWorkflowRequest("main");
        var side = CreateWorkflowRequest("side", dependsOn: [WorkflowRef.FromRefString("main")], isHead: false);
        var forced = CreateWorkflowRequest("forced", dependsOn: [WorkflowRef.FromRefString("main")], isHead: true);

        var results = await EnqueueWithCollection(repo, "is-head-persistence", [main, side, forced]);
        var mainId = results[0].WorkflowIds![0];
        var sideId = results[0].WorkflowIds![1];
        var forcedId = results[0].WorkflowIds![2];

        var mainWorkflow = await repo.GetWorkflow(mainId, "test-ns", TestContext.Current.CancellationToken);
        var sideWorkflow = await repo.GetWorkflow(sideId, "test-ns", TestContext.Current.CancellationToken);
        var forcedWorkflow = await repo.GetWorkflow(forcedId, "test-ns", TestContext.Current.CancellationToken);

        Assert.NotNull(mainWorkflow);
        Assert.NotNull(sideWorkflow);
        Assert.NotNull(forcedWorkflow);
        Assert.Null(mainWorkflow.IsHead);
        Assert.False(sideWorkflow.IsHead);
        Assert.True(forcedWorkflow.IsHead);

        // The public status projection carries the directive through to consumers.
        Assert.False(WorkflowStatusResponse.FromWorkflow(sideWorkflow).IsHead);
        Assert.Null(WorkflowStatusResponse.FromWorkflow(mainWorkflow).IsHead);
    }

    [Fact]
    public async Task Enqueue_InvisibleSideChainByRef_DoesNotPreventVisibleParentFromBecomingHead()
    {
        // Arrange
        var repo = fixture.CreateRepository();
        var main = CreateWorkflowRequest("main");
        var side = CreateWorkflowRequest("side", dependsOn: [WorkflowRef.FromRefString("main")], isHead: false);

        // Act
        var results = await EnqueueWithCollection(repo, "invisible-ref-side-chain", [main, side]);
        var mainId = results[0].WorkflowIds![0];
        var sideId = results[0].WorkflowIds![1];

        // Assert — only the visible workflow becomes the collection head
        var collection = await repo.GetCollection(
            "invisible-ref-side-chain",
            "test-ns",
            TestContext.Current.CancellationToken
        );
        Assert.NotNull(collection);
        Assert.Single(collection.Heads);
        Assert.Equal(mainId, collection.Heads[0].DatabaseId);

        // Assert — execution ordering still includes the side-chain dependency
        await using var context = fixture.CreateDbContext();
        var sideEntity = await context
            .Workflows.Include(w => w.Dependencies)
            .SingleAsync(w => w.Id == sideId, TestContext.Current.CancellationToken);
        Assert.NotNull(sideEntity.Dependencies);
        Assert.Contains(sideEntity.Dependencies, d => d.Id == mainId);
    }

    [Fact]
    public async Task Enqueue_IsHeadFalse_NextBatch_StillDependsOnOriginalHeads()
    {
        // Arrange — create a collection, enqueue invisible side-chain, then enqueue a third batch
        var repo = fixture.CreateRepository();

        // Batch 1: main workflow → becomes head
        var results1 = await EnqueueWithCollection(repo, "side-then-continue", [CreateWorkflowRequest("main")]);
        var mainId = results1[0].WorkflowIds![0];

        // Batch 2: invisible side-chain — heads should be unchanged
        var sideWf = CreateWorkflowRequest("side", dependsOnHeads: true, isHead: false);
        await EnqueueWithCollection(repo, "side-then-continue", [sideWf]);

        // Act — Batch 3: normal workflow, should depend on original head (main), not side
        var results3 = await EnqueueWithCollection(repo, "side-then-continue", [CreateWorkflowRequest("next")]);
        var nextId = results3[0].WorkflowIds![0];

        // Assert — heads updated to [next], main was consumed
        var collection = await repo.GetCollection(
            "side-then-continue",
            "test-ns",
            TestContext.Current.CancellationToken
        );
        Assert.NotNull(collection);
        Assert.Single(collection.Heads);
        Assert.Equal(nextId, collection.Heads[0].DatabaseId);

        // Assert — next depends on main (the head), not on side
        await using var context = fixture.CreateDbContext();
        var nextEntity = await context
            .Workflows.Include(w => w.Dependencies)
            .SingleAsync(w => w.Id == nextId, TestContext.Current.CancellationToken);
        Assert.NotNull(nextEntity.Dependencies);
        Assert.Contains(nextEntity.Dependencies, d => d.Id == mainId);
    }
}
