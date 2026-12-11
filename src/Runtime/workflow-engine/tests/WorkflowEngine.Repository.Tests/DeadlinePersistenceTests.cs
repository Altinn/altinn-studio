using Microsoft.EntityFrameworkCore;
using WorkflowEngine.Data.Context;
using WorkflowEngine.Models;
using WorkflowEngine.Repository.Tests.Fixtures;

namespace WorkflowEngine.Repository.Tests;

/// <summary>
/// Persistence of a workflow's <c>deadline</c>: stored at enqueue, and removed by a resume, which would otherwise fail the
/// workflow again at once.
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

    private static Task<DateTimeOffset?> GetDeadline(EngineDbContext context, Guid workflowId) =>
        context
            .Workflows.AsNoTracking()
            .Where(w => w.Id == workflowId)
            .Select(w => w.Deadline)
            .SingleAsync(TestContext.Current.CancellationToken);
}
