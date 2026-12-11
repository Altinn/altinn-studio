using System.Collections.Concurrent;
using System.Diagnostics.Metrics;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using WorkflowEngine.Data.Context;
using WorkflowEngine.Data.Migrations;
using WorkflowEngine.Data.Services;
using WorkflowEngine.Models;
using WorkflowEngine.Repository.Tests.Fixtures;
using WorkflowEngine.Telemetry;

namespace WorkflowEngine.Repository.Tests;

/// <summary>
/// Covers the two stale-handling sweeps in <c>DbMaintenanceService</c>:
/// <see cref="WorkflowEngine.Data.Services.DbMaintenanceService.ReclaimStaleWorkflows"/> and
/// <see cref="WorkflowEngine.Data.Services.DbMaintenanceService.FailPoisonedWorkflows"/>.
/// </summary>
[Collection(PostgresCollection.Name)]
public sealed class StaleSweepTests(PostgresFixture fixture) : IAsyncLifetime
{
    public async ValueTask InitializeAsync() => await fixture.Reset();

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    [Fact]
    public async Task Reclaim_StaleProcessingUnderLimit_IsResetToEnqueuedAndBumpsReclaimCount()
    {
        await using var context = fixture.CreateDbContext();
        var repo = fixture.CreateRepository();
        var maintenance = fixture.CreateMaintenanceService();

        var wf = await WorkflowTestHelper.InsertAndSetStatus(repo, context, PersistentItemStatus.Processing);

        var staleHeartbeat = DateTimeOffset.UtcNow.AddSeconds(-30);
        await context.Database.ExecuteSqlAsync(
            $"""
            UPDATE engine.workflows
            SET heartbeat_at = {staleHeartbeat}, reclaim_count = 0
            WHERE id = {wf.DatabaseId}
            """,
            TestContext.Current.CancellationToken
        );

        await maintenance.ReclaimStaleWorkflows(
            DateTimeOffset.UtcNow,
            fixture.Settings,
            TestContext.Current.CancellationToken
        );

        var dbWf = await fixture.GetWorkflow(wf.DatabaseId);
        Assert.NotNull(dbWf);
        Assert.Equal(PersistentItemStatus.Enqueued, dbWf.Status);
        Assert.Equal(1, dbWf.ReclaimCount);
        Assert.Null(dbWf.HeartbeatAt);
        Assert.Null(dbWf.LeaseToken);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ReclaimOrPoisonedFailure_MarksOnlyEachWorkflowsFirstUnfinishedStepInterrupted(bool atTheLimit)
    {
        await using var context = fixture.CreateDbContext();
        var maintenance = fixture.CreateMaintenanceService();
        int reclaimCount = atTheLimit ? fixture.Settings.MaxReclaimCount : 0;
        var oneDone = await EnqueueStaleThreeStepWorkflow(context, stepsDone: 1, reclaimCount);
        var noneDone = await EnqueueStaleThreeStepWorkflow(context, stepsDone: 0, reclaimCount);

        if (atTheLimit)
            await maintenance.FailPoisonedWorkflows(
                DateTimeOffset.UtcNow,
                fixture.Settings,
                TestContext.Current.CancellationToken
            );
        else
            await maintenance.ReclaimStaleWorkflows(
                DateTimeOffset.UtcNow,
                fixture.Settings,
                TestContext.Current.CancellationToken
            );

        bool[] oneDoneMarks = await InterruptedMarks(context, oneDone);
        bool[] noneDoneMarks = await InterruptedMarks(context, noneDone);
        Assert.Equal([false, true, false], oneDoneMarks);
        Assert.Equal([true, false, false], noneDoneMarks);
        // A test that only watches the rows stays green when someone splits the reclaim and the mark into two
        // transactions, which lets a claim run the step between them without its mark.
        var (oneDoneWorkflowTx, oneDoneMarkTx) = await TransactionIdsOfWorkflowAndItsMark(oneDone);
        var (noneDoneWorkflowTx, noneDoneMarkTx) = await TransactionIdsOfWorkflowAndItsMark(noneDone);
        Assert.Equal(oneDoneWorkflowTx, oneDoneMarkTx);
        Assert.Equal(noneDoneWorkflowTx, noneDoneMarkTx);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ReclaimOrPoisonedFailure_WaitingOnAWriteBackThatCompletesAStep_MarksTheStepAfterIt(
        bool atTheLimit
    )
    {
        var ct = TestContext.Current.CancellationToken;
        await using var context = fixture.CreateDbContext();
        var maintenance = fixture.CreateMaintenanceService();
        var wf = await EnqueueStaleThreeStepWorkflow(
            context,
            stepsDone: 0,
            atTheLimit ? fixture.Settings.MaxReclaimCount : 0
        );

        // A write-back that committed on a late retry: it completes the first step, holds the workflow row while the
        // sweep starts, and leaves the heartbeat stale, so the sweep still reclaims the workflow once it commits.
        await using var dataSource = NpgsqlDataSource.Create(fixture.ConnectionString);
        await using var writeBack = await dataSource.OpenConnectionAsync(ct);
        await using var writeBackTx = await writeBack.BeginTransactionAsync(ct);
        await using (var cmd = new NpgsqlCommand("SELECT pg_backend_pid()", writeBack, writeBackTx))
        {
            int writeBackPid = (int)(await cmd.ExecuteScalarAsync(ct))!;
            cmd.CommandText = """
                UPDATE engine.workflows SET updated_at = now() WHERE id = @id;
                UPDATE engine.steps SET status = @completed WHERE job_id = @id AND operation_id = 'step-0';
                """;
            cmd.Parameters.AddWithValue("id", wf.DatabaseId);
            cmd.Parameters.AddWithValue("completed", (int)PersistentItemStatus.Completed);
            await cmd.ExecuteNonQueryAsync(ct);

            var sweep = atTheLimit
                ? maintenance.FailPoisonedWorkflows(DateTimeOffset.UtcNow, fixture.Settings, ct)
                : maintenance.ReclaimStaleWorkflows(DateTimeOffset.UtcNow, fixture.Settings, ct);
            await WaitUntilBlockedBy(dataSource, writeBackPid, sweep, ct);
            await writeBackTx.CommitAsync(ct);
            await sweep;
        }

        var dbWf = await fixture.GetWorkflow(wf.DatabaseId);
        Assert.Null(dbWf!.LeaseToken);
        bool[] marks = await InterruptedMarks(context, wf);
        Assert.Equal([false, true, false], marks);
    }

    [Fact]
    public async Task Reclaim_FreshProcessing_IsNotTouched()
    {
        await using var context = fixture.CreateDbContext();
        var repo = fixture.CreateRepository();
        var maintenance = fixture.CreateMaintenanceService();

        var wf = await WorkflowTestHelper.InsertAndSetStatus(repo, context, PersistentItemStatus.Processing);

        var freshHeartbeat = DateTimeOffset.UtcNow;
        await context.Database.ExecuteSqlAsync(
            $"""
            UPDATE engine.workflows
            SET heartbeat_at = {freshHeartbeat}
            WHERE id = {wf.DatabaseId}
            """,
            TestContext.Current.CancellationToken
        );

        await maintenance.ReclaimStaleWorkflows(
            DateTimeOffset.UtcNow,
            fixture.Settings,
            TestContext.Current.CancellationToken
        );

        var dbWf = await fixture.GetWorkflow(wf.DatabaseId);
        Assert.NotNull(dbWf);
        Assert.Equal(PersistentItemStatus.Processing, dbWf.Status);
        Assert.Equal(0, dbWf.ReclaimCount);
    }

    [Fact]
    public async Task Reclaim_ProcessingWithNullHeartbeat_IsNotTouched()
    {
        await using var context = fixture.CreateDbContext();
        var repo = fixture.CreateRepository();
        var maintenance = fixture.CreateMaintenanceService();

        await WorkflowTestHelper.InsertAndSetStatus(repo, context, PersistentItemStatus.Processing);
        // HeartbeatAt remains NULL after InsertAndSetStatus

        await maintenance.ReclaimStaleWorkflows(
            DateTimeOffset.UtcNow,
            fixture.Settings,
            TestContext.Current.CancellationToken
        );

        // Nothing becomes Enqueued.
        var fetched = await repo.FetchAndLockWorkflows(10, TestContext.Current.CancellationToken);
        Assert.Empty(fetched);
    }

    [Fact]
    public async Task Reclaim_AtOrAboveLimit_IsLeftForPoisonedFailure()
    {
        await using var context = fixture.CreateDbContext();
        var repo = fixture.CreateRepository();
        var maintenance = fixture.CreateMaintenanceService();

        var wf = await WorkflowTestHelper.InsertAndSetStatus(repo, context, PersistentItemStatus.Processing);

        var staleHeartbeat = DateTimeOffset.UtcNow.AddSeconds(-30);
        await context.Database.ExecuteSqlAsync(
            $"""
            UPDATE engine.workflows
            SET heartbeat_at = {staleHeartbeat}, reclaim_count = {fixture.Settings.MaxReclaimCount}
            WHERE id = {wf.DatabaseId}
            """,
            TestContext.Current.CancellationToken
        );

        await maintenance.ReclaimStaleWorkflows(
            DateTimeOffset.UtcNow,
            fixture.Settings,
            TestContext.Current.CancellationToken
        );

        var dbWf = await fixture.GetWorkflow(wf.DatabaseId);
        Assert.NotNull(dbWf);
        Assert.Equal(PersistentItemStatus.Processing, dbWf.Status);
        Assert.Equal(fixture.Settings.MaxReclaimCount, dbWf.ReclaimCount);
    }

    [Fact]
    public async Task PoisonedFailure_StaleProcessingAtOrAboveLimit_IsMarkedFailed()
    {
        await using var context = fixture.CreateDbContext();
        var repo = fixture.CreateRepository();
        var maintenance = fixture.CreateMaintenanceService();

        var wf = await WorkflowTestHelper.InsertAndSetStatus(repo, context, PersistentItemStatus.Processing);

        var staleHeartbeat = DateTimeOffset.UtcNow.AddSeconds(-30);
        await context.Database.ExecuteSqlAsync(
            $"""
            UPDATE engine.workflows
            SET heartbeat_at = {staleHeartbeat}, reclaim_count = {fixture.Settings.MaxReclaimCount}
            WHERE id = {wf.DatabaseId}
            """,
            TestContext.Current.CancellationToken
        );

        await maintenance.FailPoisonedWorkflows(
            DateTimeOffset.UtcNow,
            fixture.Settings,
            TestContext.Current.CancellationToken
        );

        var dbWf = await fixture.GetWorkflow(wf.DatabaseId);
        Assert.NotNull(dbWf);
        Assert.Equal(PersistentItemStatus.Failed, dbWf.Status);
        Assert.Null(dbWf.HeartbeatAt);
        Assert.Null(dbWf.LeaseToken);
    }

    [Fact]
    public async Task PoisonedFailure_FailsTheStepTheWorkflowWasOn_SoItFallsInAFailureGroup()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var context = fixture.CreateDbContext();
        var repo = fixture.CreateRepository();
        var maintenance = fixture.CreateMaintenanceService();
        var now = DateTimeOffset.UtcNow;
        var (request, metadata, ns, labels) = WorkflowTestHelper.CreateRequest();
        var retried = new ErrorEntry(now.AddMinutes(-5), "Archive answered 503", 503, WasRetryable: true);
        var wf = await WorkflowTestHelper.EnqueueWorkflow(
            repo,
            context,
            request with
            {
                Steps =
                [
                    new StepRequest
                    {
                        OperationId = "done",
                        Command = new CommandDefinition { Type = "app" },
                    },
                    new StepRequest
                    {
                        OperationId = "running",
                        Command = new CommandDefinition { Type = "app" },
                    },
                    new StepRequest
                    {
                        OperationId = "not-started",
                        Command = new CommandDefinition { Type = "app" },
                    },
                ],
            },
            metadata,
            ns: ns,
            labels: labels
        );
        var completed = (int)PersistentItemStatus.Completed;
        var history = System.Text.Json.JsonSerializer.Serialize(
            new[] { retried },
            WorkflowEngine.Data.Constants.JsonOptions.Default
        );
        await context.Database.ExecuteSqlAsync(
            $"UPDATE engine.steps SET status = {completed} WHERE job_id = {wf.DatabaseId} AND operation_id = 'done'",
            ct
        );
        await context.Database.ExecuteSqlAsync(
            $"UPDATE engine.steps SET error_history = {history}::jsonb WHERE job_id = {wf.DatabaseId} AND operation_id = 'running'",
            ct
        );
        await context.Database.ExecuteSqlAsync(
            $"""
            UPDATE engine.workflows
            SET status = {(int)PersistentItemStatus.Processing},
                lease_token = {Guid.NewGuid()},
                heartbeat_at = {now.AddSeconds(-30)},
                reclaim_count = {fixture.Settings.MaxReclaimCount}
            WHERE id = {wf.DatabaseId}
            """,
            ct
        );

        await maintenance.FailPoisonedWorkflows(now, fixture.Settings, ct);

        var steps = (await fixture.GetWorkflow(wf.DatabaseId))!.Steps.ToDictionary(step => step.OperationId);
        Assert.Equal(PersistentItemStatus.Completed, steps["done"].Status);
        Assert.Equal(PersistentItemStatus.Enqueued, steps["not-started"].Status);
        Assert.Equal(PersistentItemStatus.Failed, steps["running"].Status);
        Assert.Equal(2, steps["running"].ErrorHistory.Count);
        var entry = steps["running"].ErrorHistory[^1];
        Assert.Equal(ErrorEntry.WorkerLostErrorType, entry.ErrorType);
        Assert.Equal(DbMaintenanceService.WorkerLostMessage, entry.Message);
        Assert.False(entry.WasRetryable);

        var group = Assert.Single(await repo.GetFailureGroups(ns, null, null, 100, 20, ct));
        Assert.Equal("running", group.StepOperationId);
        Assert.Equal(ErrorEntry.WorkerLostErrorType, group.ErrorType);
        Assert.Null(group.HttpStatusCode);
        Assert.Equal(wf.DatabaseId, group.SampleWorkflowId);
    }

    [Fact]
    public async Task PoisonedFailure_StepThatNeverWroteBack_GetsTheErrorAsItsOnlyEntry()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var context = fixture.CreateDbContext();
        var repo = fixture.CreateRepository();
        var maintenance = fixture.CreateMaintenanceService();
        var wf = await WorkflowTestHelper.InsertAndSetStatus(repo, context, PersistentItemStatus.Processing);
        await context.Database.ExecuteSqlAsync(
            $"""
            UPDATE engine.workflows
            SET heartbeat_at = {DateTimeOffset.UtcNow.AddSeconds(
                -30
            )}, reclaim_count = {fixture.Settings.MaxReclaimCount}
            WHERE id = {wf.DatabaseId}
            """,
            ct
        );

        await maintenance.FailPoisonedWorkflows(DateTimeOffset.UtcNow, fixture.Settings, ct);

        var step = Assert.Single((await fixture.GetWorkflow(wf.DatabaseId))!.Steps);
        Assert.Equal(PersistentItemStatus.Failed, step.Status);
        Assert.Equal(ErrorEntry.WorkerLostErrorType, Assert.Single(step.ErrorHistory).ErrorType);
    }

    [Fact]
    public async Task PoisonedFailure_EveryStepSavedAsCompleted_CompletesTheWorkflow()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var context = fixture.CreateDbContext();
        var repo = fixture.CreateRepository();
        var maintenance = fixture.CreateMaintenanceService();
        using var failures = new FailedWorkflowMetricCollector();
        var wf = await WorkflowTestHelper.InsertAndSetStatus(repo, context, PersistentItemStatus.Processing);
        await context.Database.ExecuteSqlAsync(
            $"UPDATE engine.steps SET status = {(int)PersistentItemStatus.Completed} WHERE job_id = {wf.DatabaseId}",
            ct
        );
        await context.Database.ExecuteSqlAsync(
            $"""
            UPDATE engine.workflows
            SET heartbeat_at = {DateTimeOffset.UtcNow.AddSeconds(
                -30
            )}, reclaim_count = {fixture.Settings.MaxReclaimCount}
            WHERE id = {wf.DatabaseId}
            """,
            ct
        );

        await maintenance.FailPoisonedWorkflows(DateTimeOffset.UtcNow, fixture.Settings, ct);

        var saved = (await fixture.GetWorkflow(wf.DatabaseId))!;
        Assert.Equal(PersistentItemStatus.Completed, saved.Status);
        Assert.Null(saved.HeartbeatAt);
        Assert.Null(saved.LeaseToken);
        var step = Assert.Single(saved.Steps);
        Assert.Equal(PersistentItemStatus.Completed, step.Status);
        Assert.Empty(step.ErrorHistory);
        Assert.Empty(failures.Measurements);
    }

    [Fact]
    public async Task PoisonedFailure_WaitingOnAWriteBackThatCompletesTheLastStep_CompletesTheWorkflow()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var context = fixture.CreateDbContext();
        var repo = fixture.CreateRepository();
        var maintenance = fixture.CreateMaintenanceService();
        var wf = await WorkflowTestHelper.InsertAndSetStatus(repo, context, PersistentItemStatus.Processing);
        await context.Database.ExecuteSqlAsync(
            $"""
            UPDATE engine.workflows
            SET heartbeat_at = {DateTimeOffset.UtcNow.AddSeconds(
                -30
            )}, reclaim_count = {fixture.Settings.MaxReclaimCount}
            WHERE id = {wf.DatabaseId}
            """,
            ct
        );

        // The step's result commits while the sweep waits for the workflow row, so the sweep's first statement, which
        // started before the commit, cannot see it.
        await using var dataSource = NpgsqlDataSource.Create(fixture.ConnectionString);
        await using var writeBack = await dataSource.OpenConnectionAsync(ct);
        await using var writeBackTx = await writeBack.BeginTransactionAsync(ct);
        await using (var cmd = new NpgsqlCommand("SELECT pg_backend_pid()", writeBack, writeBackTx))
        {
            int writeBackPid = (int)(await cmd.ExecuteScalarAsync(ct))!;
            cmd.CommandText = """
                UPDATE engine.workflows SET updated_at = now() WHERE id = @id;
                UPDATE engine.steps SET status = @completed WHERE job_id = @id;
                """;
            cmd.Parameters.AddWithValue("id", wf.DatabaseId);
            cmd.Parameters.AddWithValue("completed", (int)PersistentItemStatus.Completed);
            await cmd.ExecuteNonQueryAsync(ct);

            var sweep = maintenance.FailPoisonedWorkflows(DateTimeOffset.UtcNow, fixture.Settings, ct);
            await WaitUntilBlockedBy(dataSource, writeBackPid, sweep, ct);
            await writeBackTx.CommitAsync(ct);
            await sweep;
        }

        var saved = (await fixture.GetWorkflow(wf.DatabaseId))!;
        Assert.Equal(PersistentItemStatus.Completed, saved.Status);
        Assert.Null(saved.LeaseToken);
        var step = Assert.Single(saved.Steps);
        Assert.Equal(PersistentItemStatus.Completed, step.Status);
        Assert.Empty(step.ErrorHistory);
    }

    [Fact]
    public async Task PoisonedFailure_StepSavedAsFailed_KeepsTheStepsOwnErrorAndItsFailureGroup()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var context = fixture.CreateDbContext();
        var repo = fixture.CreateRepository();
        var maintenance = fixture.CreateMaintenanceService();
        using var failures = new FailedWorkflowMetricCollector();
        var now = DateTimeOffset.UtcNow;
        var (request, metadata, ns, labels) = WorkflowTestHelper.CreateRequest();
        var wf = await WorkflowTestHelper.EnqueueWorkflow(
            repo,
            context,
            request with
            {
                Steps =
                [
                    new StepRequest
                    {
                        OperationId = "archive",
                        Command = new CommandDefinition { Type = "app" },
                    },
                    new StepRequest
                    {
                        OperationId = "not-started",
                        Command = new CommandDefinition { Type = "app" },
                    },
                ],
            },
            metadata,
            ns: ns,
            labels: labels
        );
        var history = System.Text.Json.JsonSerializer.Serialize(
            new[] { new ErrorEntry(now.AddMinutes(-5), "Archive rejected the request", 422, false, "ArchiveRejected") },
            WorkflowEngine.Data.Constants.JsonOptions.Default
        );
        await context.Database.ExecuteSqlAsync(
            $"""
            UPDATE engine.steps
            SET status = {(int)PersistentItemStatus.Failed}, error_history = {history}::jsonb
            WHERE job_id = {wf.DatabaseId} AND operation_id = 'archive'
            """,
            ct
        );
        await context.Database.ExecuteSqlAsync(
            $"""
            UPDATE engine.workflows
            SET status = {(int)PersistentItemStatus.Processing},
                lease_token = {Guid.NewGuid()},
                heartbeat_at = {now.AddSeconds(-30)},
                reclaim_count = {fixture.Settings.MaxReclaimCount}
            WHERE id = {wf.DatabaseId}
            """,
            ct
        );

        await maintenance.FailPoisonedWorkflows(now, fixture.Settings, ct);

        var saved = (await fixture.GetWorkflow(wf.DatabaseId))!;
        Assert.Equal(PersistentItemStatus.Failed, saved.Status);
        var steps = saved.Steps.ToDictionary(step => step.OperationId);
        Assert.Equal(PersistentItemStatus.Enqueued, steps["not-started"].Status);
        Assert.Empty(steps["not-started"].ErrorHistory);
        Assert.Equal("ArchiveRejected", Assert.Single(steps["archive"].ErrorHistory).ErrorType);

        var group = Assert.Single(await repo.GetFailureGroups(ns, null, null, 100, 20, ct));
        Assert.Equal("archive", group.StepOperationId);
        Assert.Equal("ArchiveRejected", group.ErrorType);
        Assert.Equal(422, group.HttpStatusCode);

        var (_, tags) = Assert.Single(failures.Measurements);
        Assert.Equal("execution", tags["altinn.workflow_engine.reason"]);
    }

    [Fact]
    public async Task Migration_CompletesAFailedWorkflowWhoseStepsAllCompleted_AndLeavesTheOthers()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var context = fixture.CreateDbContext();
        var repo = fixture.CreateRepository();
        var failedAt = new DateTimeOffset(2026, 11, 20, 12, 0, 0, TimeSpan.Zero);
        var completed = (int)PersistentItemStatus.Completed;
        var finished = await WorkflowTestHelper.InsertAndSetStatus(repo, context, PersistentItemStatus.Failed);
        var stopped = await WorkflowTestHelper.InsertAndSetStatus(repo, context, PersistentItemStatus.Failed);
        var canceled = await WorkflowTestHelper.InsertAndSetStatus(repo, context, PersistentItemStatus.Canceled);
        await context.Database.ExecuteSqlAsync(
            $"UPDATE engine.steps SET status = {completed} WHERE job_id IN ({finished.DatabaseId}, {canceled.DatabaseId})",
            ct
        );
        await context.Database.ExecuteSqlAsync(
            $"UPDATE engine.workflows SET updated_at = {failedAt} WHERE id = {finished.DatabaseId}",
            ct
        );

        await context.Database.ExecuteSqlRawAsync(MarkStepOfWorkerLostWorkflows.CompleteWorkflowsSql, ct);
        await context.Database.ExecuteSqlRawAsync(MarkStepOfWorkerLostWorkflows.MarkStepsSql, ct);

        var saved = (await fixture.GetWorkflow(finished.DatabaseId))!;
        Assert.Equal(PersistentItemStatus.Completed, saved.Status);
        Assert.Equal(failedAt, saved.UpdatedAt);
        Assert.Empty(Assert.Single(saved.Steps).ErrorHistory);
        Assert.Equal(PersistentItemStatus.Failed, (await fixture.GetWorkflow(stopped.DatabaseId))!.Status);
        Assert.Equal(PersistentItemStatus.Canceled, (await fixture.GetWorkflow(canceled.DatabaseId))!.Status);
    }

    [Fact]
    public async Task Migration_FailsTheStepOfAWorkflowThatFailedWithoutOne_AndLeavesTheOthers()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var context = fixture.CreateDbContext();
        var repo = fixture.CreateRepository();
        var failedAt = new DateTimeOffset(2026, 11, 20, 12, 0, 0, TimeSpan.Zero);
        var failed = (int)PersistentItemStatus.Failed;
        var withoutFailedStep = await WorkflowTestHelper.InsertAndSetStatus(repo, context, PersistentItemStatus.Failed);
        var withFailedStep = await WorkflowTestHelper.InsertAndSetStatus(repo, context, PersistentItemStatus.Failed);
        var running = await WorkflowTestHelper.InsertAndSetStatus(repo, context, PersistentItemStatus.Processing);
        await context.Database.ExecuteSqlAsync(
            $"UPDATE engine.workflows SET updated_at = {failedAt} WHERE id = {withoutFailedStep.DatabaseId}",
            ct
        );
        await context.Database.ExecuteSqlAsync(
            $"UPDATE engine.steps SET status = {failed} WHERE job_id = {withFailedStep.DatabaseId}",
            ct
        );

        await context.Database.ExecuteSqlRawAsync(MarkStepOfWorkerLostWorkflows.MarkStepsSql, ct);

        var marked = Assert.Single((await fixture.GetWorkflow(withoutFailedStep.DatabaseId))!.Steps);
        Assert.Equal(PersistentItemStatus.Failed, marked.Status);
        var entry = Assert.Single(marked.ErrorHistory);
        Assert.Equal(ErrorEntry.WorkerLostErrorType, entry.ErrorType);
        Assert.Equal(DbMaintenanceService.WorkerLostMessage, entry.Message);
        Assert.Equal(failedAt, entry.Timestamp);
        Assert.Null(entry.HttpStatusCode);
        Assert.False(entry.WasRetryable);
        Assert.Empty(Assert.Single((await fixture.GetWorkflow(withFailedStep.DatabaseId))!.Steps).ErrorHistory);
        var untouched = Assert.Single((await fixture.GetWorkflow(running.DatabaseId))!.Steps);
        Assert.Equal(PersistentItemStatus.Enqueued, untouched.Status);
        Assert.Empty(untouched.ErrorHistory);
    }

    [Fact]
    public async Task PoisonedFailure_TagsFailureMetricWithIsHeadAndNamespace()
    {
        await using var context = fixture.CreateDbContext();
        var repo = fixture.CreateRepository();
        var maintenance = fixture.CreateMaintenanceService();

        using var collector = new FailedWorkflowMetricCollector();

        var wf = await WorkflowTestHelper.InsertAndSetStatus(repo, context, PersistentItemStatus.Processing);

        var staleHeartbeat = DateTimeOffset.UtcNow.AddSeconds(-30);
        await context.Database.ExecuteSqlAsync(
            $"""
            UPDATE engine.workflows
            SET heartbeat_at = {staleHeartbeat},
                reclaim_count = {fixture.Settings.MaxReclaimCount},
                is_head = FALSE
            WHERE id = {wf.DatabaseId}
            """,
            TestContext.Current.CancellationToken
        );

        await maintenance.FailPoisonedWorkflows(
            DateTimeOffset.UtcNow,
            fixture.Settings,
            TestContext.Current.CancellationToken
        );

        var dbWf = await fixture.GetWorkflow(wf.DatabaseId);
        Assert.NotNull(dbWf);
        Assert.Equal(PersistentItemStatus.Failed, dbWf.Status);

        // Poisoned finalization feeds the same head-directive alert dimension as the execution
        // failure paths: an auxiliary (is_head = false) workflow that dies poisoned gates nothing
        // and must be visible to the "false" failure alert.
        var (value, tags) = Assert.Single(collector.Measurements);
        Assert.Equal(1L, value);
        Assert.Equal("poisoned", tags["altinn.workflow_engine.reason"]);
        Assert.Equal("false", tags["altinn.workflow_engine.workflow.is_head"]);
        Assert.Equal(wf.Namespace, tags["altinn.workflow_engine.namespace"]);
    }

    /// <summary>
    /// Lightweight meter listener that collects <c>altinn.workflow_engine.workflow.execution.failed</c>
    /// measurements with their tags.
    /// </summary>
    private sealed class FailedWorkflowMetricCollector : IDisposable
    {
        private readonly MeterListener _listener;

        public ConcurrentBag<(long Value, Dictionary<string, object?> Tags)> Measurements { get; } = [];

        public FailedWorkflowMetricCollector()
        {
            _listener = new MeterListener();
            _listener.InstrumentPublished = (instrument, listener) =>
            {
                if (
                    instrument.Meter.Name == Metrics.Meter.Name
                    && instrument.Name == "altinn.workflow_engine.workflow.execution.failed"
                )
                {
                    listener.EnableMeasurementEvents(instrument);
                }
            };
            _listener.SetMeasurementEventCallback<long>(
                (_, measurement, tags, _) =>
                    Measurements.Add((measurement, tags.ToArray().ToDictionary(t => t.Key, t => t.Value)))
            );
            _listener.Start();
        }

        public void Dispose() => _listener.Dispose();
    }

    [Fact]
    public async Task PoisonedFailure_StaleProcessingUnderLimit_IsNotTouched()
    {
        await using var context = fixture.CreateDbContext();
        var repo = fixture.CreateRepository();
        var maintenance = fixture.CreateMaintenanceService();

        var wf = await WorkflowTestHelper.InsertAndSetStatus(repo, context, PersistentItemStatus.Processing);

        var staleHeartbeat = DateTimeOffset.UtcNow.AddSeconds(-30);
        await context.Database.ExecuteSqlAsync(
            $"""
            UPDATE engine.workflows
            SET heartbeat_at = {staleHeartbeat}, reclaim_count = 0
            WHERE id = {wf.DatabaseId}
            """,
            TestContext.Current.CancellationToken
        );

        await maintenance.FailPoisonedWorkflows(
            DateTimeOffset.UtcNow,
            fixture.Settings,
            TestContext.Current.CancellationToken
        );

        var dbWf = await fixture.GetWorkflow(wf.DatabaseId);
        Assert.NotNull(dbWf);
        Assert.Equal(PersistentItemStatus.Processing, dbWf.Status);
    }

    [Fact]
    public async Task Reclaim_IsIdempotent_SecondRunDoesNotBumpAgain()
    {
        await using var context = fixture.CreateDbContext();
        var repo = fixture.CreateRepository();
        var maintenance = fixture.CreateMaintenanceService();

        var wf = await WorkflowTestHelper.InsertAndSetStatus(repo, context, PersistentItemStatus.Processing);

        var staleHeartbeat = DateTimeOffset.UtcNow.AddSeconds(-30);
        await context.Database.ExecuteSqlAsync(
            $"""
            UPDATE engine.workflows
            SET heartbeat_at = {staleHeartbeat}, reclaim_count = 0
            WHERE id = {wf.DatabaseId}
            """,
            TestContext.Current.CancellationToken
        );

        await maintenance.ReclaimStaleWorkflows(
            DateTimeOffset.UtcNow,
            fixture.Settings,
            TestContext.Current.CancellationToken
        );
        await maintenance.ReclaimStaleWorkflows(
            DateTimeOffset.UtcNow,
            fixture.Settings,
            TestContext.Current.CancellationToken
        );

        var dbWf = await fixture.GetWorkflow(wf.DatabaseId);
        Assert.NotNull(dbWf);
        Assert.Equal(PersistentItemStatus.Enqueued, dbWf.Status);
        Assert.Equal(1, dbWf.ReclaimCount);
    }

    [Fact]
    public async Task SweepThenFetch_ReclaimedRowSurfacesAsEnqueued()
    {
        // End-to-end: sweep resets a stale Processing row to Enqueued; the next fetch picks it up.
        await using var context = fixture.CreateDbContext();
        var repo = fixture.CreateRepository();
        var maintenance = fixture.CreateMaintenanceService();

        var wf = await WorkflowTestHelper.InsertAndSetStatus(repo, context, PersistentItemStatus.Processing);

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

        var fetched = Assert.Single(workflows);
        Assert.Equal(wf.DatabaseId, fetched.DatabaseId);
        Assert.Equal(2, fetched.ReclaimCount);
        Assert.NotNull(fetched.LeaseToken);
    }

    [Fact]
    public async Task ProgressiveReclaim_EventuallyFailsPoisoned()
    {
        await using var context = fixture.CreateDbContext();
        var repo = fixture.CreateRepository();
        var maintenance = fixture.CreateMaintenanceService();

        var wf = await WorkflowTestHelper.InsertAndSetStatus(repo, context, PersistentItemStatus.Processing);
        var maxReclaim = fixture.Settings.MaxReclaimCount;

        for (var i = 1; i <= maxReclaim; i++)
        {
            // Force row back into stale-Processing with the expected ReclaimCount and run reclaim.
            var staleHeartbeat = DateTimeOffset.UtcNow.AddSeconds(-30);
            await context.Database.ExecuteSqlAsync(
                $"""
                UPDATE engine.workflows
                SET status = {PersistentItemStatus.Processing},
                    heartbeat_at = {staleHeartbeat},
                    reclaim_count = {i - 1}
                WHERE id = {wf.DatabaseId}
                """,
                TestContext.Current.CancellationToken
            );

            await maintenance.ReclaimStaleWorkflows(
                DateTimeOffset.UtcNow,
                fixture.Settings,
                TestContext.Current.CancellationToken
            );

            var dbWf = await fixture.GetWorkflow(wf.DatabaseId);
            Assert.NotNull(dbWf);
            Assert.Equal(PersistentItemStatus.Enqueued, dbWf.Status);
            Assert.Equal(i, dbWf.ReclaimCount);
        }

        // One more stale Processing at the reclaim limit — the poisoned sweep marks it Failed.
        var finalStaleHeartbeat = DateTimeOffset.UtcNow.AddSeconds(-30);
        await context.Database.ExecuteSqlAsync(
            $"""
            UPDATE engine.workflows
            SET status = {PersistentItemStatus.Processing},
                heartbeat_at = {finalStaleHeartbeat}
            WHERE id = {wf.DatabaseId}
            """,
            TestContext.Current.CancellationToken
        );

        await maintenance.FailPoisonedWorkflows(
            DateTimeOffset.UtcNow,
            fixture.Settings,
            TestContext.Current.CancellationToken
        );

        var poisonedWf = await fixture.GetWorkflow(wf.DatabaseId);
        Assert.NotNull(poisonedWf);
        Assert.Equal(PersistentItemStatus.Failed, poisonedWf.Status);
        Assert.Null(poisonedWf.HeartbeatAt);
        Assert.Null(poisonedWf.LeaseToken);
    }

    private async Task<Workflow> EnqueueStaleThreeStepWorkflow(EngineDbContext context, int stepsDone, int reclaimCount)
    {
        var repo = fixture.CreateRepository();
        var (request, metadata, ns, labels) = WorkflowTestHelper.CreateRequest();
        request = request with
        {
            Steps =
            [
                .. Enumerable
                    .Range(0, 3)
                    .Select(i => new StepRequest
                    {
                        OperationId = $"step-{i}",
                        Command = new CommandDefinition { Type = "app" },
                    }),
            ],
        };
        var wf = await WorkflowTestHelper.EnqueueWorkflow(repo, context, request, metadata, ns: ns, labels: labels);
        // Unfinished steps stay Enqueued: the in-flight step's own Processing write is best-effort, so the sweep must
        // not depend on it.
        await context.Database.ExecuteSqlAsync(
            $"""
            UPDATE engine.steps SET status = {(int)PersistentItemStatus.Completed}
            WHERE job_id = {wf.DatabaseId} AND processing_order < {stepsDone}
            """,
            TestContext.Current.CancellationToken
        );
        await context.Database.ExecuteSqlAsync(
            $"""
            UPDATE engine.workflows
            SET status = {(int)PersistentItemStatus.Processing},
                lease_token = {Guid.NewGuid()},
                heartbeat_at = {DateTimeOffset.UtcNow.AddSeconds(-30)},
                reclaim_count = {reclaimCount}
            WHERE id = {wf.DatabaseId}
            """,
            TestContext.Current.CancellationToken
        );
        return wf;
    }

    private static async Task<bool[]> InterruptedMarks(EngineDbContext context, Workflow wf) =>
        await context
            .Steps.AsNoTracking()
            .Where(s => s.JobId == wf.DatabaseId)
            .OrderBy(s => s.ProcessingOrder)
            .Select(s => s.InterruptedAt != null)
            .ToArrayAsync(TestContext.Current.CancellationToken);

    private async Task<(string Workflow, string Mark)> TransactionIdsOfWorkflowAndItsMark(Workflow wf)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var conn = new NpgsqlConnection(fixture.ConnectionString);
        await conn.OpenAsync(ct);
        await using var cmd = new NpgsqlCommand(
            """
            SELECT w.xmin::text, s.xmin::text
            FROM engine.workflows w
            JOIN engine.steps s ON s.job_id = w.id AND s.interrupted_at IS NOT NULL
            WHERE w.id = @id
            """,
            conn
        );
        cmd.Parameters.AddWithValue("id", wf.DatabaseId);
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        Assert.True(await reader.ReadAsync(ct));
        var ids = (reader.GetString(0), reader.GetString(1));
        Assert.False(await reader.ReadAsync(ct));
        return ids;
    }

    private static async Task WaitUntilBlockedBy(NpgsqlDataSource dataSource, int pid, Task sweep, CancellationToken ct)
    {
        await using var conn = await dataSource.OpenConnectionAsync(ct);
        await using var cmd = new NpgsqlCommand(
            "SELECT count(*) FROM pg_stat_activity WHERE @pid = ANY(pg_blocking_pids(pid))",
            conn
        );
        cmd.Parameters.AddWithValue("pid", pid);
        var deadline = DateTimeOffset.UtcNow.AddSeconds(10);
        while ((long)(await cmd.ExecuteScalarAsync(ct))! == 0)
        {
            if (sweep.IsCompleted)
            {
                await sweep;
                Assert.Fail("The sweep finished without waiting on the write-back's row lock");
            }
            Assert.True(DateTimeOffset.UtcNow < deadline, "The sweep never waited on the write-back's row lock");
            await Task.Delay(20, ct);
        }
    }
}
