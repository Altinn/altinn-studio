using System.Data.Common;
using System.Diagnostics.Metrics;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Npgsql;
using WorkflowEngine.Data;
using WorkflowEngine.Models;
using WorkflowEngine.Repository.Tests.Fixtures;
using WorkflowEngine.Telemetry;

namespace WorkflowEngine.Repository.Tests;

[Collection(PostgresCollection.Name)]
public sealed class LeaseTokenTests(PostgresFixture fixture) : IAsyncLifetime
{
    public async ValueTask InitializeAsync() => await fixture.Reset();

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    // ----- Fetch issues fresh lease tokens -----

    [Fact]
    public async Task FetchAndLock_IssuesLeaseToken_OnFreshFetch()
    {
        await using var context = fixture.CreateDbContext();
        var repo = fixture.CreateRepository();

        var enqueued = await WorkflowTestHelper.InsertAndSetStatus(repo, context, PersistentItemStatus.Enqueued);
        Assert.Null(enqueued.LeaseToken);

        var workflows = await repo.FetchAndLockWorkflows(10, TestContext.Current.CancellationToken);

        var fetched = Assert.Single(workflows);
        Assert.NotNull(fetched.LeaseToken);

        var dbWf = await fixture.GetWorkflow(enqueued.DatabaseId);
        Assert.NotNull(dbWf);
        Assert.Equal(fetched.LeaseToken, dbWf.LeaseToken);
    }

    [Fact]
    public async Task FetchAndLock_IssuesFreshLeaseToken_AfterReclaim()
    {
        // Reclaim now happens in DbMaintenanceService — it resets the row to Enqueued
        // and the next fetch stamps a new LeaseToken.
        await using var context = fixture.CreateDbContext();
        var repo = fixture.CreateRepository();
        var maintenance = fixture.CreateMaintenanceService();

        var wf = await WorkflowTestHelper.InsertAndSetStatus(repo, context, PersistentItemStatus.Processing);
        var tokenBefore = wf.LeaseToken;

        var staleHeartbeat = DateTimeOffset.UtcNow.AddSeconds(-30);
        await context.Database.ExecuteSqlAsync(
            $"""
            UPDATE engine.workflows
            SET heartbeat_at = {staleHeartbeat}, reclaim_count = 1
            WHERE id = {wf.DatabaseId}
            """,
            TestContext.Current.CancellationToken
        );

        await maintenance.ReclaimStaleWorkflows(
            DateTimeOffset.UtcNow,
            fixture.Settings,
            TestContext.Current.CancellationToken
        );

        var workflows = await repo.FetchAndLockWorkflows(10, TestContext.Current.CancellationToken);

        var reclaimed = Assert.Single(workflows);
        Assert.NotEqual(tokenBefore, reclaimed.LeaseToken);

        var dbWf = await fixture.GetWorkflow(wf.DatabaseId);
        Assert.NotNull(dbWf);
        Assert.Equal(reclaimed.LeaseToken, dbWf.LeaseToken);
        Assert.Equal(2, dbWf.ReclaimCount);
    }

    public enum AfterReclaim
    {
        ClaimedByAnotherHost,
        NotClaimedYet,
        FailedAsPoisoned,
    }

    [Theory]
    [InlineData(AfterReclaim.ClaimedByAnotherHost)]
    [InlineData(AfterReclaim.NotClaimedYet)]
    [InlineData(AfterReclaim.FailedAsPoisoned)]
    public async Task FetchAndLock_RowReclaimedBetweenClaimAndLoad_IsNotReturnedAndCountsAsLeaseLost(AfterReclaim after)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var context = fixture.CreateDbContext();
        var otherHost = fixture.CreateRepository();
        var wf = await WorkflowTestHelper.InsertAndSetStatus(otherHost, context, PersistentItemStatus.Enqueued);

        var beforeLoad = new BeforeClaimLoad(async () =>
        {
            int reclaimCount = after == AfterReclaim.FailedAsPoisoned ? fixture.Settings.MaxReclaimCount : 0;
            var staleHeartbeat = DateTimeOffset.UtcNow.AddMinutes(-1);
            await using var stallContext = fixture.CreateDbContext();
            await stallContext.Database.ExecuteSqlAsync(
                $"UPDATE engine.workflows SET heartbeat_at = {staleHeartbeat}, reclaim_count = {reclaimCount} WHERE id = {wf.DatabaseId}",
                ct
            );
            var maintenance = fixture.CreateMaintenanceService();
            await maintenance.FailPoisonedWorkflows(DateTimeOffset.UtcNow, fixture.Settings, ct);
            await maintenance.ReclaimStaleWorkflows(DateTimeOffset.UtcNow, fixture.Settings, ct);
            if (after == AfterReclaim.ClaimedByAnotherHost)
                Assert.Single(await otherHost.FetchAndLockWorkflows(10, ct));
        });
        var stalledHost = fixture.CreateRepositoryWithInterceptor(beforeLoad);
        using var leaseLost = new LeaseLostCounter();

        var fetched = await stalledHost.FetchAndLockWorkflows(10, ct);

        Assert.True(beforeLoad.Fired);
        Assert.Empty(fetched);
        Assert.Equal(1, leaseLost.Total);
    }

    /// <summary>
    /// Runs an action once, right before <c>FetchAndLockWorkflows</c> loads the rows its claim returned.
    /// </summary>
    private sealed class BeforeClaimLoad(Func<Task> action) : DbCommandInterceptor
    {
        private int _fired;

        public bool Fired => Volatile.Read(ref _fired) == 1;

        public override async ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command,
            CommandEventData eventData,
            InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default
        )
        {
            // The claim is the statement with SKIP LOCKED; the next reader is the load.
            if (
                !command.CommandText.Contains("SKIP LOCKED", StringComparison.Ordinal)
                && Interlocked.Exchange(ref _fired, 1) == 0
            )
                await action();

            return result;
        }
    }

    private sealed class LeaseLostCounter : IDisposable
    {
        private readonly MeterListener _listener = new();
        private long _total;

        public long Total => Interlocked.Read(ref _total);

        public LeaseLostCounter()
        {
            _listener.InstrumentPublished = (instrument, listener) =>
            {
                if (instrument.Meter.Name == Metrics.Meter.Name && instrument.Name == Metrics.WorkflowsLeaseLost.Name)
                    listener.EnableMeasurementEvents(instrument);
            };
            _listener.SetMeasurementEventCallback<long>((_, value, _, _) => Interlocked.Add(ref _total, value));
            _listener.Start();
        }

        public void Dispose() => _listener.Dispose();
    }

    // ----- Heartbeat honors lease token -----

    [Fact]
    public async Task BatchUpdateHeartbeats_WithStaleLeaseToken_DoesNotUpdateHeartbeat()
    {
        await using var context = fixture.CreateDbContext();
        var repo = fixture.CreateRepository();

        var wf = await WorkflowTestHelper.InsertAndSetStatus(repo, context, PersistentItemStatus.Processing);

        var pastTime = DateTimeOffset.UtcNow.AddMinutes(-5);
        await context.Database.ExecuteSqlAsync(
            $"""
            UPDATE engine.workflows
            SET heartbeat_at = {pastTime}, updated_at = {pastTime}
            WHERE id = {wf.DatabaseId}
            """,
            TestContext.Current.CancellationToken
        );

        var lost = await repo.BatchUpdateHeartbeats(
            [(wf.DatabaseId, Guid.NewGuid())],
            TimeSpan.FromSeconds(10),
            TestContext.Current.CancellationToken
        );

        Assert.Equal([wf.DatabaseId], lost);
        var dbWf = await fixture.GetWorkflow(wf.DatabaseId);
        Assert.NotNull(dbWf);
        Assert.Equal(pastTime.ToUnixTimeSeconds(), dbWf.HeartbeatAt!.Value.ToUnixTimeSeconds());
    }

    [Fact]
    public async Task BatchUpdateHeartbeats_WithMatchingLeaseToken_UpdatesHeartbeat()
    {
        await using var context = fixture.CreateDbContext();
        var repo = fixture.CreateRepository();

        var wf = await WorkflowTestHelper.InsertAndSetStatus(repo, context, PersistentItemStatus.Processing);

        var pastTime = DateTimeOffset.UtcNow.AddMinutes(-5);
        await context.Database.ExecuteSqlAsync(
            $"""
            UPDATE engine.workflows
            SET heartbeat_at = {pastTime}, updated_at = {pastTime}
            WHERE id = {wf.DatabaseId}
            """,
            TestContext.Current.CancellationToken
        );

        var lost = await repo.BatchUpdateHeartbeats(
            [(wf.DatabaseId, wf.LeaseToken!.Value)],
            TimeSpan.FromSeconds(10),
            TestContext.Current.CancellationToken
        );

        Assert.Empty(lost);
        var dbWf = await fixture.GetWorkflow(wf.DatabaseId);
        Assert.NotNull(dbWf);
        Assert.True(dbWf.HeartbeatAt > pastTime);
    }

    [Fact]
    public async Task BatchUpdateHeartbeats_RecentWriteSkipsTheHeartbeat_DoesNotReportTheLeaseLost()
    {
        await using var context = fixture.CreateDbContext();
        var repo = fixture.CreateRepository();

        var wf = await WorkflowTestHelper.InsertAndSetStatus(repo, context, PersistentItemStatus.Processing);
        await context.Database.ExecuteSqlAsync(
            $"UPDATE engine.workflows SET updated_at = now() WHERE id = {wf.DatabaseId}",
            TestContext.Current.CancellationToken
        );
        var before = await fixture.GetWorkflow(wf.DatabaseId);

        var lost = await repo.BatchUpdateHeartbeats(
            [(wf.DatabaseId, wf.LeaseToken!.Value)],
            TimeSpan.FromMinutes(10),
            TestContext.Current.CancellationToken
        );

        Assert.Empty(lost);
        var after = await fixture.GetWorkflow(wf.DatabaseId);
        Assert.NotNull(before?.HeartbeatAt);
        Assert.Equal(before.HeartbeatAt, after?.HeartbeatAt);
    }

    [Fact]
    public async Task BatchUpdateHeartbeats_AfterACancelRequest_StillUpdatesHeartbeat()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var context = fixture.CreateDbContext();
        var repo = fixture.CreateRepository();
        var wf = await WorkflowTestHelper.InsertAndSetStatus(repo, context, PersistentItemStatus.Processing);
        var pastTime = DateTimeOffset.UtcNow.AddMinutes(-5);
        await context.Database.ExecuteSqlAsync(
            $"UPDATE engine.workflows SET heartbeat_at = {pastTime}, updated_at = {pastTime} WHERE id = {wf.DatabaseId}",
            ct
        );
        Assert.True(await repo.RequestCancellation(wf.DatabaseId, wf.Namespace, DateTimeOffset.UtcNow, ct));

        var lost = await repo.BatchUpdateHeartbeats(
            [(wf.DatabaseId, wf.LeaseToken!.Value)],
            TimeSpan.FromSeconds(10),
            ct
        );

        Assert.Empty(lost);
        var dbWf = await fixture.GetWorkflow(wf.DatabaseId);
        Assert.NotNull(dbWf);
        Assert.True(dbWf.HeartbeatAt > pastTime.AddMinutes(1));
    }

    [Fact]
    public async Task BatchUpdateHeartbeats_RowNoLongerProcessing_ReportsTheLeaseLost()
    {
        await using var context = fixture.CreateDbContext();
        var repo = fixture.CreateRepository();

        var reclaimed = await WorkflowTestHelper.InsertAndSetStatus(repo, context, PersistentItemStatus.Processing);
        var held = await WorkflowTestHelper.InsertAndSetStatus(repo, context, PersistentItemStatus.Processing);

        // The stale sweep has put it back in the queue, without a lease.
        await context.Database.ExecuteSqlAsync(
            $"""
            UPDATE engine.workflows
            SET status = {(int)PersistentItemStatus.Enqueued}, lease_token = NULL, heartbeat_at = NULL
            WHERE id = {reclaimed.DatabaseId}
            """,
            TestContext.Current.CancellationToken
        );

        var lost = await repo.BatchUpdateHeartbeats(
            [(reclaimed.DatabaseId, reclaimed.LeaseToken!.Value), (held.DatabaseId, held.LeaseToken!.Value)],
            TimeSpan.FromSeconds(10),
            TestContext.Current.CancellationToken
        );

        Assert.Equal([reclaimed.DatabaseId], lost);
    }

    // ----- Write-back honors lease token -----

    [Fact]
    public async Task BatchUpdateWorkflowsAndSteps_WithMatchingLeaseToken_Accepts()
    {
        await using var context = fixture.CreateDbContext();
        var repo = fixture.CreateRepository();

        var wf = await WorkflowTestHelper.InsertAndSetStatus(repo, context, PersistentItemStatus.Processing);
        wf.Status = PersistentItemStatus.Completed;
        foreach (var s in wf.Steps)
            s.Status = PersistentItemStatus.Completed;

        var result = await repo.BatchUpdateWorkflowsAndSteps(
            [new BatchWorkflowStatusUpdate(wf, wf.Steps)],
            TestContext.Current.CancellationToken
        );

        Assert.Single(result.Accepted);
        Assert.Equal(wf.DatabaseId, result.Accepted[0]);
        Assert.Empty(result.Rejected);

        var dbWf = await fixture.GetWorkflow(wf.DatabaseId);
        Assert.NotNull(dbWf);
        Assert.Equal(PersistentItemStatus.Completed, dbWf.Status);
    }

    [Fact]
    public async Task BatchUpdateWorkflowsAndSteps_StaysProcessing_KeepsANewerHeartbeat()
    {
        await using var context = fixture.CreateDbContext();
        var repo = fixture.CreateRepository();

        var wf = await WorkflowTestHelper.InsertAndSetStatus(repo, context, PersistentItemStatus.Processing);
        wf.Status = PersistentItemStatus.Processing;
        var newerHeartbeat = DateTimeOffset.UtcNow.AddMinutes(5);
        await context.Database.ExecuteSqlAsync(
            $"UPDATE engine.workflows SET heartbeat_at = {newerHeartbeat} WHERE id = {wf.DatabaseId}",
            TestContext.Current.CancellationToken
        );

        var result = await repo.BatchUpdateWorkflowsAndSteps(
            [new BatchWorkflowStatusUpdate(wf, wf.Steps)],
            TestContext.Current.CancellationToken
        );

        Assert.Equal([wf.DatabaseId], result.Accepted);
        var dbWf = await fixture.GetWorkflow(wf.DatabaseId);
        Assert.NotNull(dbWf);
        Assert.Equal(newerHeartbeat.ToUnixTimeSeconds(), dbWf.HeartbeatAt!.Value.ToUnixTimeSeconds());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task BatchUpdateHeartbeats_WaitingOnAnotherWrite_ReportsTheLeaseLostOnlyIfThatWriteTookIt(
        bool reclaimed
    )
    {
        var ct = TestContext.Current.CancellationToken;
        await using var context = fixture.CreateDbContext();
        var repo = fixture.CreateRepository();
        var wf = await WorkflowTestHelper.InsertAndSetStatus(repo, context, PersistentItemStatus.Processing);
        var pastTime = DateTimeOffset.UtcNow.AddMinutes(-5);
        await context.Database.ExecuteSqlAsync(
            $"UPDATE engine.workflows SET heartbeat_at = {pastTime}, updated_at = {pastTime} WHERE id = {wf.DatabaseId}",
            ct
        );

        // Either the sweep reclaims the row, or the worker's own write-back moves updated_at past the heartbeat's filter.
        await using var otherWrite = fixture.CreateDbContext();
        await using var tx = await otherWrite.Database.BeginTransactionAsync(ct);
        var otherWritePid = ((NpgsqlConnection)otherWrite.Database.GetDbConnection()).ProcessID;
        if (reclaimed)
            await otherWrite.Database.ExecuteSqlAsync(
                $"""
                UPDATE engine.workflows
                SET status = {(int)PersistentItemStatus.Enqueued},
                    lease_token = NULL,
                    heartbeat_at = NULL,
                    updated_at = now()
                WHERE id = {wf.DatabaseId}
                """,
                ct
            );
        else
            await otherWrite.Database.ExecuteSqlAsync(
                $"UPDATE engine.workflows SET heartbeat_at = now(), updated_at = now() WHERE id = {wf.DatabaseId}",
                ct
            );

        var heartbeat = repo.BatchUpdateHeartbeats(
            [(wf.DatabaseId, wf.LeaseToken!.Value)],
            TimeSpan.FromSeconds(10),
            ct
        );
        await fixture.WaitUntilBlockedBy(otherWritePid, heartbeat, ct);
        await tx.CommitAsync(ct);

        Guid[] expected = reclaimed ? [wf.DatabaseId] : [];
        Assert.Equal(expected, await heartbeat);
    }

    [Fact]
    public async Task BatchUpdateHeartbeats_KeepsANewerHeartbeat()
    {
        await using var context = fixture.CreateDbContext();
        var repo = fixture.CreateRepository();

        var wf = await WorkflowTestHelper.InsertAndSetStatus(repo, context, PersistentItemStatus.Processing);
        var pastTime = DateTimeOffset.UtcNow.AddMinutes(-5);
        var newerHeartbeat = DateTimeOffset.UtcNow.AddMinutes(5);
        await context.Database.ExecuteSqlAsync(
            $"""
            UPDATE engine.workflows
            SET heartbeat_at = {newerHeartbeat}, updated_at = {pastTime}
            WHERE id = {wf.DatabaseId}
            """,
            TestContext.Current.CancellationToken
        );

        var lost = await repo.BatchUpdateHeartbeats(
            [(wf.DatabaseId, wf.LeaseToken!.Value)],
            TimeSpan.FromSeconds(10),
            TestContext.Current.CancellationToken
        );

        Assert.Empty(lost);
        var dbWf = await fixture.GetWorkflow(wf.DatabaseId);
        Assert.NotNull(dbWf);
        Assert.Equal(newerHeartbeat.ToUnixTimeSeconds(), dbWf.HeartbeatAt!.Value.ToUnixTimeSeconds());
    }

    [Fact]
    public async Task BatchUpdateWorkflowsAndSteps_WithStaleLeaseToken_Rejects_AndDoesNotModifyRow()
    {
        await using var context = fixture.CreateDbContext();
        var repo = fixture.CreateRepository();

        var wf = await WorkflowTestHelper.InsertAndSetStatus(repo, context, PersistentItemStatus.Processing);
        var originalStatus = (await fixture.GetWorkflow(wf.DatabaseId))!.Status;

        // Caller sends a stale token — simulates a reclaimed-out zombie worker
        wf.LeaseToken = Guid.NewGuid();
        wf.Status = PersistentItemStatus.Completed;

        var result = await repo.BatchUpdateWorkflowsAndSteps(
            [new BatchWorkflowStatusUpdate(wf, [])],
            TestContext.Current.CancellationToken
        );

        Assert.Empty(result.Accepted);
        Assert.Single(result.Rejected);
        Assert.Equal(wf.DatabaseId, result.Rejected[0]);

        var dbWf = await fixture.GetWorkflow(wf.DatabaseId);
        Assert.NotNull(dbWf);
        Assert.Equal(originalStatus, dbWf.Status);
    }

    [Fact]
    public async Task BatchUpdateWorkflowsAndSteps_MixedBatch_PartiallyAccepts()
    {
        await using var context = fixture.CreateDbContext();
        var repo = fixture.CreateRepository();

        var good = await WorkflowTestHelper.InsertAndSetStatus(repo, context, PersistentItemStatus.Processing);
        var stale = await WorkflowTestHelper.InsertAndSetStatus(repo, context, PersistentItemStatus.Processing);

        good.Status = PersistentItemStatus.Completed;
        foreach (var s in good.Steps)
            s.Status = PersistentItemStatus.Completed;
        stale.LeaseToken = Guid.NewGuid();
        stale.Status = PersistentItemStatus.Completed;

        var result = await repo.BatchUpdateWorkflowsAndSteps(
            [new BatchWorkflowStatusUpdate(good, good.Steps), new BatchWorkflowStatusUpdate(stale, stale.Steps)],
            TestContext.Current.CancellationToken
        );

        Assert.Single(result.Accepted);
        Assert.Equal(good.DatabaseId, result.Accepted[0]);
        Assert.Single(result.Rejected);
        Assert.Equal(stale.DatabaseId, result.Rejected[0]);

        Assert.Equal(PersistentItemStatus.Completed, (await fixture.GetWorkflow(good.DatabaseId))!.Status);
        Assert.Equal(PersistentItemStatus.Processing, (await fixture.GetWorkflow(stale.DatabaseId))!.Status);
    }

    [Fact]
    public async Task BatchUpdateWorkflowsAndSteps_RejectedWorkflow_DoesNotWriteItsSteps()
    {
        await using var context = fixture.CreateDbContext();
        var repo = fixture.CreateRepository();

        var wf = await WorkflowTestHelper.InsertAndSetStatus(repo, context, PersistentItemStatus.Processing);
        var step = wf.Steps.Single();
        var originalStepStatus = step.Status;

        // Mutate both workflow and step state, then swap the lease token
        wf.LeaseToken = Guid.NewGuid();
        wf.Status = PersistentItemStatus.Completed;
        step.Status = PersistentItemStatus.Completed;

        var result = await repo.BatchUpdateWorkflowsAndSteps(
            [new BatchWorkflowStatusUpdate(wf, [step])],
            TestContext.Current.CancellationToken
        );

        Assert.Empty(result.Accepted);
        Assert.Single(result.Rejected);

        // The step must not have been written — it belongs to a workflow we no longer own.
        var dbWf = await fixture.GetWorkflow(wf.DatabaseId);
        Assert.NotNull(dbWf);
        var dbStep = Assert.Single(dbWf.Steps);
        Assert.Equal(originalStepStatus, dbStep.Status);
    }
}
