using Microsoft.EntityFrameworkCore;
using WorkflowEngine.Data;
using WorkflowEngine.Data.Context;
using WorkflowEngine.Models;
using WorkflowEngine.Repository.Tests.Fixtures;

namespace WorkflowEngine.Repository.Tests;

/// <summary>
/// Persistence of a workflow's <c>deadline</c>: stored at enqueue, written back as the handler left it (a deferral that
/// parks the workflow removes it there), and removed by a resume, which would otherwise fail the workflow again at once.
/// </summary>
[Collection(PostgresCollection.Name)]
public sealed class DeadlinePersistenceTests(PostgresFixture fixture) : IAsyncLifetime
{
    private static readonly DateTimeOffset _deadline = new(2026, 12, 10, 12, 0, 0, TimeSpan.Zero);

    public async ValueTask InitializeAsync() => await fixture.Reset();

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    [Fact]
    public async Task Enqueue_StoresTheDeadline()
    {
        await using var context = fixture.CreateDbContext();
        var repo = fixture.CreateRepository();
        var (request, metadata, ns, labels) = WorkflowTestHelper.CreateRequest();

        var workflow = await WorkflowTestHelper.EnqueueWorkflow(
            repo,
            context,
            request with
            {
                Deadline = _deadline,
            },
            metadata,
            ns: ns,
            labels: labels
        );

        Assert.Equal(_deadline, workflow.Deadline);
    }

    [Fact]
    public async Task ResumeWorkflow_RemovesTheDeadline()
    {
        await using var context = fixture.CreateDbContext();
        var repo = fixture.CreateRepository();
        var workflow = await WorkflowTestHelper.InsertAndSetStatus(repo, context, PersistentItemStatus.Failed);
        await context.Database.ExecuteSqlAsync(
            $"UPDATE engine.workflows SET deadline = {_deadline} WHERE id = {workflow.DatabaseId}",
            TestContext.Current.CancellationToken
        );

        await repo.ResumeWorkflow(
            workflow.DatabaseId,
            workflow.Namespace,
            _deadline.AddMinutes(1),
            cascade: false,
            TestContext.Current.CancellationToken
        );

        Assert.Null(await GetDeadline(context, workflow.DatabaseId));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task StatusWrite_StoresTheDeadlineAsTheHandlerLeftIt(bool handlerKeepsIt)
    {
        // Whether a deferral ends the deadline is the handler's call; a parked workflow's status does not decide it.
        await using var context = fixture.CreateDbContext();
        var repo = fixture.CreateRepository();
        var deadline = DateTimeOffset.UtcNow.AddHours(1);
        deadline = deadline.AddTicks(-(deadline.Ticks % TimeSpan.TicksPerMicrosecond));
        var (request, metadata, ns, labels) = WorkflowTestHelper.CreateRequest();
        await WorkflowTestHelper.EnqueueWorkflow(
            repo,
            context,
            request with
            {
                Deadline = deadline,
            },
            metadata,
            ns: ns,
            labels: labels
        );
        var claimed = Assert.Single(await repo.FetchAndLockWorkflows(10, TestContext.Current.CancellationToken));
        var step = Assert.Single(claimed.Steps);
        step.Status = PersistentItemStatus.Waiting;
        claimed.Status = PersistentItemStatus.Waiting;
        claimed.BackoffUntil = DateTimeOffset.UtcNow.AddMinutes(10);
        if (!handlerKeepsIt)
        {
            claimed.Deadline = null;
        }

        var writeBack = await repo.BatchUpdateWorkflowsAndSteps(
            [new BatchWorkflowStatusUpdate(claimed, [step])],
            TestContext.Current.CancellationToken
        );

        Assert.Equal([claimed.DatabaseId], writeBack.Accepted);
        Assert.Equal(handlerKeepsIt ? deadline : null, await GetDeadline(context, claimed.DatabaseId));
    }

    private static Task<DateTimeOffset?> GetDeadline(EngineDbContext context, Guid workflowId) =>
        context
            .Workflows.AsNoTracking()
            .Where(w => w.Id == workflowId)
            .Select(w => w.Deadline)
            .SingleAsync(TestContext.Current.CancellationToken);
}
