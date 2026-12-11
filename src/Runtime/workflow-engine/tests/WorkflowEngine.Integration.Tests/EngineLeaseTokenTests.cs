using System.Data.Common;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Testcontainers.PostgreSql;
using WireMock;
using WireMock.RequestBuilders;
using WireMock.ResponseBuilders;
using WireMock.Server;
using WorkflowEngine.Commands.Webhook;
using WorkflowEngine.Core;
using WorkflowEngine.Data.Context;
using WorkflowEngine.Data.Entities;
using WorkflowEngine.Data.Services;
using WorkflowEngine.Models;
using WorkflowEngine.TestKit;

namespace WorkflowEngine.Integration.Tests;

/// <summary>
/// Hosts that lose a workflow's lease to another host: one that fires a webhook (external side effect) and then
/// discovers its lease has been revoked, whose write-back must be rejected without overwriting the new owner's state,
/// and one that stalls between claiming a workflow and loading it, which must not run it at all.
/// </summary>
public sealed class EngineLeaseTokenTests : IAsyncLifetime, IEngineDatabaseFixture
{
    private const string TestNamespace = "ttd:lease-token-tests";

    private static string WorkflowsPath => $"/api/v1/{Uri.EscapeDataString(TestNamespace)}/workflows";

    private readonly PostgreSqlContainer _postgres = new PostgreSqlBuilder("postgres:18").Build();

    public string EngineConnectionString => _postgres.GetConnectionString();
    private WireMockServer _wireMock = null!;

    public async ValueTask InitializeAsync()
    {
        await _postgres.StartAsync();
        await new DbMigrationService(NullLogger<DbMigrationService>.Instance).Migrate(_postgres.GetConnectionString());
        _wireMock = WireMockServer.Start();
    }

    public async ValueTask DisposeAsync()
    {
        _wireMock.Stop();
        _wireMock.Dispose();
        await _postgres.DisposeAsync();
    }

    [Fact]
    public async Task Worker_LosesLeaseMidStep_WritebackRejected_StateSurvives()
    {
        using var telemetry = new TelemetryCollector();

        // The WireMock callback swaps in this token behind the worker's back.
        // After the worker's writeback is rejected, this token must still be on the row.
        var swappedInToken = Guid.NewGuid();

        // Bridges the webhook callback (sync, different thread) to the test's async flow.
        var workflowIdKnown = new TaskCompletionSource<Guid>(TaskCreationOptions.RunContinuationsAsynchronously);
        var webhookHit = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        _wireMock.Reset();
        _wireMock
            .Given(Request.Create().WithPath("/zombie").UsingAnyMethod())
            .RespondWith(
                Response
                    .Create()
                    .WithCallback(_ =>
                    {
                        var id = workflowIdKnown.Task.GetAwaiter().GetResult();
                        using var ctx = CreateDbContext();
#pragma warning disable CA1849 // WireMock callback is sync; async alternative requires a different overload
                        ctx.Database.ExecuteSqlInterpolated(
                            $"UPDATE engine.workflows SET lease_token = {swappedInToken} WHERE id = {id}"
                        );
#pragma warning restore CA1849
                        webhookHit.TrySetResult();
                        return new ResponseMessage { StatusCode = 200 };
                    })
            );

        await using var factory = CreateFactory();

        // Act
        var workflowId = await EnqueueWorkflow(factory, CreateWebhookStep("/zombie"));
        workflowIdKnown.SetResult(workflowId);

        // Webhook fires → callback swaps token → webhook returns 200 → worker attempts
        // writeback → CAS fails → LeaseLostException → processor exits cleanly.
        await webhookHit.Task.WaitAsync(TimeSpan.FromSeconds(15), TestContext.Current.CancellationToken);

        // The lease-lost counter should tick when the worker's writeback is rejected.
        await telemetry.WaitForCounterTotal("altinn.workflow_engine.workflow.execution.lease_lost", minValue: 1);
        Assert.All(
            telemetry.GetMeasurements("altinn.workflow_engine.workflow.execution.lease_lost"),
            m => Assert.Empty(m.Tags)
        );

        // Assert: DB state reflects the reclaim, not the zombie's intended completion.
        await AssertZombieWritebackRejected(workflowId, swappedInToken);
    }

    [Fact]
    public async Task Worker_LosesLeaseDuringASlowCommand_StopsAtTheNextHeartbeat()
    {
        using var telemetry = new TelemetryCollector();
        var swappedInToken = Guid.NewGuid();

        // The call outlasts the test: only the heartbeat noticing the lost lease can end the attempt in time.
        _wireMock.Reset();
        var webhookHit = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseWebhook = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _wireMock
            .Given(Request.Create().WithPath("/slow").UsingAnyMethod())
            .RespondWith(
                Response
                    .Create()
                    .WithCallback(async _ =>
                    {
                        webhookHit.TrySetResult();
                        await Task.WhenAny(releaseWebhook.Task, Task.Delay(TimeSpan.FromMinutes(2)));
                        return new ResponseMessage { StatusCode = 200 };
                    })
            );

        await using var factory = CreateFactory(builder =>
        {
            builder.UseSetting("EngineSettings:HeartbeatInterval", "00:00:00.2000000");
            builder.UseSetting("EngineSettings:StaleWorkflowThreshold", "00:01:00");
            builder.UseSetting("EngineSettings:DefaultStepCommandTimeout", "00:05:00");
        });
        Assert.Equal(
            TimeSpan.FromMilliseconds(200),
            factory.Services.GetRequiredService<IOptions<EngineSettings>>().Value.HeartbeatInterval
        );

        try
        {
            var workflowId = await EnqueueWorkflow(factory, CreateWebhookStep("/slow"));
            await WaitForStepStarted(workflowId);
            await webhookHit.Task.WaitAsync(TimeSpan.FromSeconds(15), TestContext.Current.CancellationToken);

            // Another worker takes the workflow while this one waits on the call.
            await using (var context = CreateDbContext())
            {
                await context.Database.ExecuteSqlAsync(
                    $"UPDATE engine.workflows SET lease_token = {swappedInToken} WHERE id = {workflowId}",
                    TestContext.Current.CancellationToken
                );
            }

            await telemetry.WaitForActivity(
                a =>
                    a.OperationName == "WorkflowHandler.Handle"
                    && a.GetTagItem("altinn.workflow_engine.workflow.id") is Guid id
                    && id == workflowId
                    && a.GetTagItem("error.type") is "lease_lost",
                timeout: TimeSpan.FromSeconds(10)
            );
            await AssertZombieWritebackRejected(workflowId, swappedInToken);
        }
        finally
        {
            releaseWebhook.TrySetResult();
        }
    }

    [Fact]
    public async Task WorkflowReclaimedBetweenClaimAndLoad_RunsOnlyOnTheHostThatClaimsItNext()
    {
        const string path = "/stalled-claim";
        int stepRuns = 0;
        var stepEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var stepEnteredAgain = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var finishStep = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _wireMock.Reset();
        _wireMock
            .Given(Request.Create().WithPath(path).UsingAnyMethod())
            .RespondWith(
                Response
                    .Create()
                    .WithCallback(async _ =>
                    {
                        var entered = Interlocked.Increment(ref stepRuns) == 1 ? stepEntered : stepEnteredAgain;
                        entered.TrySetResult();
                        await finishStep.Task.WaitAsync(TimeSpan.FromSeconds(30));
                        return new ResponseMessage { StatusCode = 200 };
                    })
            );

        var gate = new LoadAfterClaimGate();
        await using var stalledHost = CreateFastReclaimHost(gate);
        var workflowId = await EnqueueWorkflow(stalledHost, CreateWebhookStep(path));
        await gate.Reached.Task.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);

        // The stalled host sends no heartbeat for a workflow it has not loaded, so the sweep reclaims it.
        await WaitUntil(async () =>
            await ReadRow(workflowId) is { Status: PersistentItemStatus.Enqueued, ReclaimCount: 1 }
        );
        await using var otherHost = CreateFastReclaimHost();
        otherHost.StartServer();
        await stepEntered.Task.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);

        // The stalled host loads the row while the other host is inside the step. With its one worker it is done with
        // the workflow once it either fetches again or enters the step itself; only then may the other host finish.
        gate.Release.SetResult();
        await Task.WhenAny(gate.FetchedAgain.Task, stepEnteredAgain.Task)
            .WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
        finishStep.SetResult();
        await WaitUntil(async () => await ReadRow(workflowId) is { Status: PersistentItemStatus.Completed });

        Assert.Equal(1, Volatile.Read(ref stepRuns));
    }

    // -- Helpers --

    /// <summary>
    /// Waits until the step's start is written, so the worker is inside the command and its own writes are done.
    /// </summary>
    private async Task WaitForStepStarted(Guid workflowId)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        cts.CancelAfter(TimeSpan.FromSeconds(15));
        while (true)
        {
            await using var context = CreateDbContext();
            var started = await context.Steps.AnyAsync(
                s => s.JobId == workflowId && s.Status == PersistentItemStatus.Processing,
                cts.Token
            );
            if (started)
                return;
            await Task.Delay(50, cts.Token);
        }
    }

    private async Task AssertZombieWritebackRejected(Guid workflowId, Guid expectedToken)
    {
        // Give the writeback attempt time to land and be rejected.
        await Task.Delay(500, TestContext.Current.CancellationToken);

        await using var context = CreateDbContext();
        var wf = await context
            .Workflows.Include(w => w.Steps)
            .SingleAsync(w => w.Id == workflowId, TestContext.Current.CancellationToken);

        Assert.NotEqual(PersistentItemStatus.Completed, wf.Status);
        Assert.Equal(expectedToken, wf.LeaseToken);
        Assert.All(wf.Steps, s => Assert.NotEqual(PersistentItemStatus.Completed, s.Status));
    }

    private EngineWebApplicationFactory<Program> CreateFactory(Action<IWebHostBuilder>? configure = null) =>
        new(
            _postgres.GetConnectionString(),
            builder =>
            {
                builder.UseSetting("EngineSettings:Concurrency:MaxWorkers", "1");
                configure?.Invoke(builder);
            }
        );

    private EngineWebApplicationFactory<Program> CreateFastReclaimHost(LoadAfterClaimGate? gate = null) =>
        new(
            _postgres.GetConnectionString(),
            builder =>
            {
                // Development terminates every database connection at startup, the stalled host's load among them.
                builder.UseEnvironment("Docker");
                builder.UseSetting("EngineSettings:Concurrency:MaxWorkers", "1");
                builder.UseSetting("EngineSettings:HeartbeatInterval", "00:00:01");
                builder.UseSetting("EngineSettings:StaleWorkflowThreshold", "00:00:02");
                builder.UseSetting("EngineSettings:MaintenanceInterval", "00:00:00.2500000");
                if (gate is not null)
                    builder.ConfigureTestServices(services =>
                        services.ConfigureDbContext<EngineDbContext>(options => options.AddInterceptors(gate))
                    );
            }
        );

    private async Task<WorkflowEntity> ReadRow(Guid workflowId)
    {
        await using var context = CreateDbContext();
        return await context
            .Workflows.AsNoTracking()
            .SingleAsync(w => w.Id == workflowId, TestContext.Current.CancellationToken);
    }

    private static async Task WaitUntil(Func<Task<bool>> condition)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(20));
        while (!await condition())
            await Task.Delay(50, timeout.Token);
    }

    private static async Task<Guid> EnqueueWorkflow(
        EngineWebApplicationFactory<Program> factory,
        params StepRequest[] steps
    )
    {
        using var client = factory.CreateClient();
        var request = new WorkflowEnqueueRequest
        {
            Context = JsonSerializer.SerializeToElement(new { test = "lease-token" }),
            Workflows = [new WorkflowRequest { OperationId = "lease-test", Steps = steps }],
        };
        using var msg = new HttpRequestMessage(HttpMethod.Post, WorkflowsPath);
        msg.Content = JsonContent.Create(request);
        msg.Headers.Add(WorkflowMetadataConstants.Headers.IdempotencyKey, $"idem-{Guid.NewGuid()}");

        var response = await client.SendAsync(msg);
        response.EnsureSuccessStatusCode();

        var body = await response.Content.ReadFromJsonAsync<WorkflowEnqueueResponse.Accepted>();
        Assert.NotNull(body);
        return body.Workflows.Single().DatabaseId;
    }

    private StepRequest CreateWebhookStep(string path) =>
        new()
        {
            OperationId = path,
            Command = WebhookCommand.Create(
                new WebhookCommandData { Uri = $"http://localhost:{_wireMock.Port}{path}" }
            ),
        };

    private EngineDbContext CreateDbContext()
    {
        var options = new DbContextOptionsBuilder<EngineDbContext>().UseNpgsql(_postgres.GetConnectionString()).Options;
        return new EngineDbContext(options);
    }

    /// <summary>
    /// Holds the processor once, right before it loads the workflows it has just claimed: the statement after the
    /// claiming UPDATE in <c>FetchAndLockWorkflows</c>. Signals the processor's next claim after that.
    /// </summary>
    private sealed class LoadAfterClaimGate : DbCommandInterceptor
    {
        private int _armed = 1;

        public TaskCompletionSource Reached { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource FetchedAgain { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public override async ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command,
            CommandEventData eventData,
            InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default
        )
        {
            if (IsLoadAfterClaim(command) && Interlocked.Exchange(ref _armed, 0) == 1)
            {
                Reached.TrySetResult();
                await Release.Task.WaitAsync(cancellationToken);
            }
            else if (Release.Task.IsCompleted && command.CommandText.Contains("SKIP LOCKED", StringComparison.Ordinal))
            {
                FetchedAgain.TrySetResult();
            }

            return await base.ReaderExecutingAsync(command, eventData, result, cancellationToken);
        }

        // The load selects whole workflow rows by a list of ids; the claim is the statement with SKIP LOCKED.
        private bool IsLoadAfterClaim(DbCommand command) =>
            Volatile.Read(ref _armed) == 1
            && command.CommandText.Contains("engine.workflows", StringComparison.Ordinal)
            && command.CommandText.Contains("lease_token", StringComparison.Ordinal)
            && !command.CommandText.Contains("SKIP LOCKED", StringComparison.Ordinal)
            && command.Parameters.Cast<DbParameter>().Any(p => p.Value is IEnumerable<Guid> ids && ids.Any());
    }
}
