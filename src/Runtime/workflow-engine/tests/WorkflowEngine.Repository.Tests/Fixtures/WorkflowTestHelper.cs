using Microsoft.EntityFrameworkCore;
using WorkflowEngine.Data;
using WorkflowEngine.Data.Context;
using WorkflowEngine.Data.Repository;
using WorkflowEngine.Models;

namespace WorkflowEngine.Repository.Tests.Fixtures;

internal static class WorkflowTestHelper
{
    public static async Task<BatchEnqueueResult[]> EnqueueWorkflows(
        IEngineRepository repository,
        WorkflowRequestMetadata metadata,
        IReadOnlyList<WorkflowRequest> workflows,
        string? idempotencyKey = null,
        string ns = "test-namespace",
        Dictionary<string, string>? labels = null
    )
    {
        var resolvedKey =
            idempotencyKey
            ?? (string.IsNullOrEmpty(metadata.IdempotencyKey) ? Guid.NewGuid().ToString("N") : metadata.IdempotencyKey);
        var resolvedMetadata = metadata with { Namespace = ns, IdempotencyKey = resolvedKey };

        var request = new WorkflowEnqueueRequest { Labels = labels, Workflows = workflows };

        var buffered = new BufferedEnqueueRequest(
            request,
            resolvedMetadata,
            Guid.NewGuid().ToByteArray(),
            new TaskCompletionSource<WorkflowEnqueueOutcome>(TaskCreationOptions.RunContinuationsAsynchronously)
        );

        return await repository.BatchEnqueueWorkflows([buffered], TestContext.Current.CancellationToken);
    }

    public static async Task<Workflow> EnqueueWorkflow(
        IEngineRepository repository,
        EngineDbContext context,
        WorkflowRequest request,
        WorkflowRequestMetadata metadata,
        string? idempotencyKey = null,
        string ns = "test-namespace",
        Dictionary<string, string>? labels = null
    )
    {
        var results = await EnqueueWorkflows(repository, metadata, [request], idempotencyKey, ns: ns, labels: labels);
        var result = Assert.Single(results);
        Assert.Equal(BatchEnqueueResultStatus.Created, result.Status);

        var workflowId = Assert.Single(result.WorkflowIds!);
        var entity = await context
            .Workflows.Include(w => w.Steps)
            .Include(w => w.Dependencies)
            .Include(w => w.Links)
            .SingleAsync(w => w.Id == workflowId, TestContext.Current.CancellationToken);

        return entity.ToDomainModel();
    }

    public static (
        WorkflowRequest Request,
        WorkflowRequestMetadata Metadata,
        string Namespace,
        Dictionary<string, string> Labels
    ) CreateRequest(
        string? ns = null,
        IEnumerable<Guid>? dependencies = null,
        IEnumerable<Guid>? links = null,
        string org = "ttd",
        string app = "test-app",
        DateTimeOffset? startAt = null
    )
    {
        ns ??= Guid.NewGuid().ToString("N");

        var request = new WorkflowRequest
        {
            OperationId = "next",
            Steps =
            [
                new StepRequest
                {
                    OperationId = "test-step",
                    Command = new CommandDefinition { Type = "app" },
                },
            ],
            StartAt = startAt,
            DependsOn = dependencies?.Select(id => (WorkflowRef)id).ToList(),
            Links = links?.Select(id => (WorkflowRef)id).ToList(),
        };

        var metadata = new WorkflowRequestMetadata(ns, Guid.NewGuid().ToString("N"), null, DateTimeOffset.UtcNow, null);
        var labels = new Dictionary<string, string> { ["org"] = org, ["app"] = app };

        return (request, metadata, ns, labels);
    }

    /// <summary>
    /// Stamps a fresh <see cref="Workflow.LeaseToken"/> on both the DB row and the in-memory
    /// workflow, mirroring what <c>FetchAndLockWorkflows</c> does to the column. Use this for
    /// tests that bypass the fetch path but still call write-back APIs that assert the token.
    /// </summary>
    public static async Task AssignLeaseToken(EngineDbContext context, Workflow workflow)
    {
        var leaseToken = Guid.NewGuid();
        await context.Database.ExecuteSqlAsync(
            $"UPDATE engine.workflows SET lease_token = {leaseToken} WHERE id = {workflow.DatabaseId}",
            TestContext.Current.CancellationToken
        );
        workflow.LeaseToken = leaseToken;
    }

    /// <summary>
    /// Enqueues a workflow and sets its row to <paramref name="status"/>. The returned workflow's
    /// in-memory <see cref="Workflow.Status"/> stays <c>Enqueued</c>: set it before a write-back, or
    /// the write-back stores <c>Enqueued</c>, clears the lease and makes the next write a silent no-op.
    /// Each call gets a new random namespace unless <paramref name="ns"/> is passed, and dependencies
    /// across namespaces are refused, so pass the same <paramref name="ns"/> to related workflows.
    /// </summary>
    public static async Task<Workflow> InsertAndSetStatus(
        IEngineRepository repository,
        EngineDbContext context,
        PersistentItemStatus status,
        string? ns = null,
        IEnumerable<Guid>? dependencies = null,
        string org = "ttd",
        string app = "test-app"
    )
    {
        var (request, metadata, tid, labels) = CreateRequest(ns: ns, dependencies: dependencies, org: org, app: app);

        var workflow = await EnqueueWorkflow(repository, context, request, metadata, ns: tid, labels: labels);

        // Write the row the engine would have: only a claimed (Processing) workflow holds a lease and a heartbeat,
        // and a completed one completed its steps.
        var statusInt = (int)status;
        if (status == PersistentItemStatus.Processing)
        {
            var leaseToken = Guid.NewGuid();
            await context.Database.ExecuteSqlAsync(
                $"""
                UPDATE engine.workflows
                SET status = {statusInt}, lease_token = {leaseToken}, heartbeat_at = now()
                WHERE id = {workflow.DatabaseId}
                """,
                TestContext.Current.CancellationToken
            );
            workflow.LeaseToken = leaseToken;
        }
        else
        {
            await context.Database.ExecuteSqlAsync(
                $"UPDATE engine.workflows SET status = {statusInt} WHERE id = {workflow.DatabaseId}",
                TestContext.Current.CancellationToken
            );
        }

        if (status == PersistentItemStatus.Completed)
        {
            await context.Database.ExecuteSqlAsync(
                $"UPDATE engine.steps SET status = {statusInt} WHERE job_id = {workflow.DatabaseId}",
                TestContext.Current.CancellationToken
            );
        }

        return workflow;
    }
}
