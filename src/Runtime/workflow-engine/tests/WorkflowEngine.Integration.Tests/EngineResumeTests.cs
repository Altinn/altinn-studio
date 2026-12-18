using System.Data.Common;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Testcontainers.PostgreSql;
using WireMock.RequestBuilders;
using WireMock.ResponseBuilders;
using WireMock.Server;
using WorkflowEngine.Commands.Webhook;
using WorkflowEngine.Data.Context;
using WorkflowEngine.Data.Services;
using WorkflowEngine.Models;
using WorkflowEngine.TestKit;

namespace WorkflowEngine.Integration.Tests;

/// <summary>
/// Integration tests for workflow resume.
/// Each test creates its own <see cref="EngineWebApplicationFactory{TProgram}"/> because their
/// timing is sensitive and tests must not share in-flight state.
/// </summary>
public sealed class EngineResumeTests : IAsyncLifetime, IEngineDatabaseFixture
{
    private const string TestNamespace = "ttd:resume-tests";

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
    public async Task Resume_FailedWorkflow_CompletesSuccessfully()
    {
        SetupWireMock();
        _wireMock
            .Given(Request.Create().WithPath("/will-fail").UsingAnyMethod())
            .AtPriority(1)
            .RespondWith(Response.Create().WithStatusCode(500));

        await using var factory = CreateFactory();
        var workflowId = await EnqueueWorkflow(factory, CreateWebhookStep("/will-fail"));

        // Wait for the workflow to fail (MaxRetries: 0 means immediate failure)
        await WaitForTerminalStatus(workflowId, PersistentItemStatus.Failed);

        // Reconfigure WireMock to succeed
        _wireMock.Reset();
        SetupWireMock();

        // Resume via the API
        using var client = factory.CreateClient();
        using var resumeResponse = await client.PostAsync(
            $"{WorkflowsPath}/{workflowId}/resume?cascade=false",
            content: null,
            cancellationToken: TestContext.Current.CancellationToken
        );
        Assert.Equal(HttpStatusCode.Accepted, resumeResponse.StatusCode);

        var body = await resumeResponse.Content.ReadFromJsonAsync<ResumeWorkflowResponse>(
            TestContext.Current.CancellationToken
        );
        Assert.NotNull(body);
        Assert.Equal(workflowId, body.WorkflowId);
        Assert.Empty(body.CascadeResumed);

        // Wait for the workflow to complete
        await WaitForTerminalStatus(workflowId, PersistentItemStatus.Completed);

        await using var context = CreateDbContext();
        var workflow = await context
            .Workflows.Include(w => w.Steps)
            .SingleAsync(w => w.Id == workflowId, cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal(PersistentItemStatus.Completed, workflow.Status);
    }

    [Fact]
    public async Task Resume_StepWhoseRetryDurationRanOut_RetriesAgainAfterTheResume()
    {
        // The second step's retry allowance is measured from the first step's completion, which a
        // resume leaves alone. The resume must give the step a new allowance, or its first error
        // after the resume fails the workflow again.
        SetupWireMock();
        _wireMock
            .Given(Request.Create().WithPath("/keeps-failing").UsingAnyMethod())
            .AtPriority(1)
            .RespondWith(Response.Create().WithStatusCode(500));

        await using var factory = CreateFactory();
        var flakyStep = CreateWebhookStep("/keeps-failing") with
        {
            RetryStrategy = RetryStrategy.Constant(
                TimeSpan.FromMilliseconds(100),
                maxDuration: TimeSpan.FromSeconds(1)
            ),
        };
        var workflowId = await EnqueueWorkflow(factory, CreateWebhookStep("/ok"), flakyStep);

        await WaitForTerminalStatus(workflowId, PersistentItemStatus.Failed);

        _wireMock.Reset();
        SetupWireMock();
        _wireMock
            .Given(Request.Create().WithPath("/keeps-failing").UsingAnyMethod())
            .InScenario("fails-once-after-resume")
            .WillSetStateTo("failed-once")
            .RespondWith(Response.Create().WithStatusCode(500));
        _wireMock
            .Given(Request.Create().WithPath("/keeps-failing").UsingAnyMethod())
            .InScenario("fails-once-after-resume")
            .WhenStateIs("failed-once")
            .RespondWith(Response.Create().WithStatusCode(200));

        using var client = factory.CreateClient();
        using var resumeResponse = await client.PostAsync(
            $"{WorkflowsPath}/{workflowId}/resume?cascade=false",
            content: null,
            cancellationToken: TestContext.Current.CancellationToken
        );
        Assert.Equal(HttpStatusCode.Accepted, resumeResponse.StatusCode);

        await WaitForTerminalStatus(workflowId, PersistentItemStatus.Completed);
    }

    [Fact]
    public async Task Resume_CanceledWorkflow_CompletesSuccessfully()
    {
        SetupWireMock();
        _wireMock
            .Given(Request.Create().WithPath("/slow-resume").UsingAnyMethod())
            .AtPriority(1)
            .RespondWith(Response.Create().WithStatusCode(200).WithDelay(TimeSpan.FromSeconds(5)));

        await using var factory = CreateFactory();
        var workflowId = await EnqueueWorkflow(factory, CreateWebhookStep("/slow-resume"));

        // Wait for step to start processing, then cancel
        await WaitForStepProcessing(factory, workflowId);

        using var client = factory.CreateClient();
        using var cancelResponse = await client.PostAsync(
            $"{WorkflowsPath}/{workflowId}/cancel",
            content: null,
            cancellationToken: TestContext.Current.CancellationToken
        );
        Assert.True(cancelResponse.IsSuccessStatusCode);

        await WaitForTerminalStatus(workflowId, PersistentItemStatus.Canceled);

        // Reconfigure WireMock to respond fast
        _wireMock.Reset();
        SetupWireMock();

        // Resume
        using var resumeResponse = await client.PostAsync(
            $"{WorkflowsPath}/{workflowId}/resume?cascade=false",
            content: null,
            cancellationToken: TestContext.Current.CancellationToken
        );
        Assert.Equal(HttpStatusCode.Accepted, resumeResponse.StatusCode);

        await WaitForTerminalStatus(workflowId, PersistentItemStatus.Completed);
    }

    [Fact]
    public async Task Resume_WithCascade_ResumesDependentWorkflows()
    {
        SetupWireMock();
        _wireMock
            .Given(Request.Create().WithPath("/fail-parent").UsingAnyMethod())
            .AtPriority(1)
            .RespondWith(Response.Create().WithStatusCode(500));

        await using var factory = CreateFactory();

        // Enqueue A (will fail) and B (depends on A, will DependencyFail)
        using var client = factory.CreateClient();
        var request = new WorkflowEnqueueRequest
        {
            Context = JsonSerializer.SerializeToElement(new { test = "cascade-resume" }),
            Workflows =
            [
                new WorkflowRequest
                {
                    Ref = "parent",
                    OperationId = "parent-op",
                    Steps = [CreateWebhookStep("/fail-parent")],
                },
                new WorkflowRequest
                {
                    Ref = "child",
                    OperationId = "child-op",
                    Steps = [CreateWebhookStep("/child-step")],
                    DependsOn = ["parent"],
                },
            ],
        };

        using var enqueueMsg = new HttpRequestMessage(HttpMethod.Post, WorkflowsPath)
        {
            Content = JsonContent.Create(request),
        };
        enqueueMsg.Headers.Add(WorkflowMetadataConstants.Headers.IdempotencyKey, $"idem-{Guid.NewGuid()}");

        var enqueueResponse = await client.SendAsync(enqueueMsg, TestContext.Current.CancellationToken);
        enqueueResponse.EnsureSuccessStatusCode();

        var enqueueBody = await enqueueResponse.Content.ReadFromJsonAsync<WorkflowEnqueueResponse.Accepted>(
            TestContext.Current.CancellationToken
        );
        Assert.NotNull(enqueueBody);

        var parentId = enqueueBody.Workflows.Single(w => w.Ref == "parent").DatabaseId;
        var childId = enqueueBody.Workflows.Single(w => w.Ref == "child").DatabaseId;

        // Wait for parent to fail and child to become DependencyFailed
        await WaitForTerminalStatus(parentId, PersistentItemStatus.Failed);
        await WaitForTerminalStatus(childId, PersistentItemStatus.DependencyFailed);

        // Reconfigure WireMock to succeed
        _wireMock.Reset();
        SetupWireMock();

        // Resume parent with cascade
        using var resumeResponse = await client.PostAsync(
            $"{WorkflowsPath}/{parentId}/resume?cascade=true",
            content: null,
            cancellationToken: TestContext.Current.CancellationToken
        );
        Assert.Equal(HttpStatusCode.Accepted, resumeResponse.StatusCode);

        var resumeBody = await resumeResponse.Content.ReadFromJsonAsync<ResumeWorkflowResponse>(
            TestContext.Current.CancellationToken
        );
        Assert.NotNull(resumeBody);
        Assert.Equal(parentId, resumeBody.WorkflowId);
        Assert.Contains(childId, resumeBody.CascadeResumed);

        // Both should eventually complete
        await WaitForTerminalStatus(parentId, PersistentItemStatus.Completed);
        await WaitForTerminalStatus(childId, PersistentItemStatus.Completed);
    }

    [Fact]
    public async Task Resume_WithoutCascade_DependentSelfHealsViaMaintenanceSweep()
    {
        // Even without cascade, a dependent left in DependencyFailed must recover on its own once the
        // parent it depends on completes — the DbMaintenanceService dependency-recovery sweep re-enqueues it.
        SetupWireMock();
        _wireMock
            .Given(Request.Create().WithPath("/fail-parent-heal").UsingAnyMethod())
            .AtPriority(1)
            .RespondWith(Response.Create().WithStatusCode(500));

        // Run the maintenance sweep aggressively so the test does not wait a full minute.
        await using var factory = new EngineWebApplicationFactory<Program>(
            _postgres.GetConnectionString(),
            builder =>
            {
                builder.UseSetting("EngineSettings:Concurrency:MaxWorkers", "5");
                builder.UseSetting("EngineSettings:DefaultStepRetryStrategy:MaxRetries", "0");
                builder.UseSetting("EngineSettings:MaintenanceInterval", "00:00:00.2500000");
            }
        );

        using var client = factory.CreateClient();
        var request = new WorkflowEnqueueRequest
        {
            Context = JsonSerializer.SerializeToElement(new { test = "self-heal" }),
            Workflows =
            [
                new WorkflowRequest
                {
                    Ref = "parent",
                    OperationId = "parent-op",
                    Steps = [CreateWebhookStep("/fail-parent-heal")],
                },
                new WorkflowRequest
                {
                    Ref = "child",
                    OperationId = "child-op",
                    Steps = [CreateWebhookStep("/child-step")],
                    DependsOn = ["parent"],
                },
            ],
        };

        using var enqueueMsg = new HttpRequestMessage(HttpMethod.Post, WorkflowsPath)
        {
            Content = JsonContent.Create(request),
        };
        enqueueMsg.Headers.Add(WorkflowMetadataConstants.Headers.IdempotencyKey, $"idem-{Guid.NewGuid()}");

        var enqueueResponse = await client.SendAsync(enqueueMsg, TestContext.Current.CancellationToken);
        enqueueResponse.EnsureSuccessStatusCode();

        var enqueueBody = await enqueueResponse.Content.ReadFromJsonAsync<WorkflowEnqueueResponse.Accepted>(
            TestContext.Current.CancellationToken
        );
        Assert.NotNull(enqueueBody);

        var parentId = enqueueBody.Workflows.Single(w => w.Ref == "parent").DatabaseId;
        var childId = enqueueBody.Workflows.Single(w => w.Ref == "child").DatabaseId;

        await WaitForTerminalStatus(parentId, PersistentItemStatus.Failed);
        await WaitForTerminalStatus(childId, PersistentItemStatus.DependencyFailed);

        // Reconfigure WireMock to succeed, then resume the parent WITHOUT cascade.
        _wireMock.Reset();
        SetupWireMock();

        using var resumeResponse = await client.PostAsync(
            $"{WorkflowsPath}/{parentId}/resume?cascade=false",
            content: null,
            cancellationToken: TestContext.Current.CancellationToken
        );
        Assert.Equal(HttpStatusCode.Accepted, resumeResponse.StatusCode);

        var resumeBody = await resumeResponse.Content.ReadFromJsonAsync<ResumeWorkflowResponse>(
            TestContext.Current.CancellationToken
        );
        Assert.NotNull(resumeBody);
        Assert.Empty(resumeBody.CascadeResumed);

        // Parent completes from the resume; the child recovers only because the maintenance sweep
        // re-enqueues it once the parent dependency is Completed.
        await WaitForTerminalStatus(parentId, PersistentItemStatus.Completed);
        await WaitForTerminalStatus(childId, PersistentItemStatus.Completed, TimeSpan.FromSeconds(30));
    }

    [Fact]
    public async Task Resume_BetweenClaimAndDependencyLoad_DependentWaitsForTheResumedDependency()
    {
        const string parentPath = "/parent-resumed-during-claim";
        const string dependentPath = "/dependent-claimed-before-resume";
        var parentRunTime = TimeSpan.FromSeconds(2);

        SetupWireMock();
        _wireMock
            .Given(Request.Create().WithPath(parentPath).UsingAnyMethod())
            .AtPriority(1)
            .RespondWith(Response.Create().WithStatusCode(500));

        var hook = new ClaimLoadHook();
        await using var factory = new EngineWebApplicationFactory<Program>(
            _postgres.GetConnectionString(),
            builder =>
            {
                builder.UseSetting("EngineSettings:Concurrency:MaxWorkers", "5");
                builder.UseSetting("EngineSettings:DefaultStepRetryStrategy:MaxRetries", "0");
                builder.UseSetting("EngineSettings:MaintenanceInterval", "00:00:00.2500000");
                builder.ConfigureTestServices(services =>
                    services.ConfigureDbContext<EngineDbContext>(options => options.AddInterceptors(hook))
                );
            }
        );
        using var client = factory.CreateClient();

        var parentId = await EnqueueWorkflow(factory, CreateWebhookStep(parentPath));
        await WaitForTerminalStatus(parentId, PersistentItemStatus.Failed);

        _wireMock.Reset();
        SetupWireMock();
        _wireMock
            .Given(Request.Create().WithPath(parentPath).UsingAnyMethod())
            .AtPriority(1)
            .RespondWith(Response.Create().WithStatusCode(200).WithDelay(parentRunTime));

        ResumeWorkflowResponse? resumed = null;
        hook.Arm(
            notLoading: parentId,
            async () =>
            {
                using var resumeClient = factory.CreateClient();
                using var response = await resumeClient.PostAsync(
                    $"{WorkflowsPath}/{parentId}/resume?cascade=true",
                    content: null
                );
                Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
                resumed = await response.Content.ReadFromJsonAsync<ResumeWorkflowResponse>();
            }
        );

        // The parent is Failed, so the claim gate lets the dependent through, and the resume lands before its load.
        var dependentId = await EnqueueDependentWorkflow(client, parentId, dependentPath);
        await hook.Fired.Task.WaitAsync(TimeSpan.FromSeconds(15), TestContext.Current.CancellationToken);

        // The cascade found the dependent claimed, not DependencyFailed, so the race was hit.
        Assert.NotNull(resumed);
        Assert.Empty(resumed.CascadeResumed);

        await WaitForTerminalStatus(parentId, PersistentItemStatus.Completed);
        await WaitForTerminalStatus(dependentId, PersistentItemStatus.Completed, TimeSpan.FromSeconds(30));

        var parentRunStarted = _wireMock
            .LogEntries.Where(e => e.RequestMessage.Path == parentPath)
            .Max(e => e.RequestMessage.DateTime);
        var dependentRunStarted = Assert
            .Single(_wireMock.LogEntries, e => e.RequestMessage.Path == dependentPath)
            .RequestMessage.DateTime;
        Assert.True(
            dependentRunStarted >= parentRunStarted + parentRunTime,
            $"Dependent ran at {dependentRunStarted:O}, its dependency from {parentRunStarted:O} for {parentRunTime}."
        );
    }

    [Fact]
    public async Task Resume_CompletedWorkflow_Returns409()
    {
        SetupWireMock();

        await using var factory = CreateFactory();
        var workflowId = await EnqueueWorkflow(factory, CreateWebhookStep("/quick-done"));

        await WaitForTerminalStatus(workflowId, PersistentItemStatus.Completed);

        using var client = factory.CreateClient();
        using var resumeResponse = await client.PostAsync(
            $"{WorkflowsPath}/{workflowId}/resume?cascade=false",
            content: null,
            cancellationToken: TestContext.Current.CancellationToken
        );

        Assert.Equal(HttpStatusCode.Conflict, resumeResponse.StatusCode);
    }

    [Fact]
    public async Task Resume_NonExistentWorkflow_Returns404()
    {
        await using var factory = CreateFactory();
        var fakeId = Guid.NewGuid();

        using var client = factory.CreateClient();
        using var resumeResponse = await client.PostAsync(
            $"{WorkflowsPath}/{fakeId}/resume?cascade=false",
            content: null,
            cancellationToken: TestContext.Current.CancellationToken
        );

        Assert.Equal(HttpStatusCode.NotFound, resumeResponse.StatusCode);
    }

    // -- Helpers --

    /// <summary>
    /// Resets WireMock and adds a low-priority catch-all 200 stub.
    /// </summary>
    private void SetupWireMock()
    {
        _wireMock
            .Given(Request.Create().UsingAnyMethod())
            .AtPriority(int.MaxValue)
            .RespondWith(Response.Create().WithStatusCode(200));
    }

    private EngineWebApplicationFactory<Program> CreateFactory() =>
        new(
            _postgres.GetConnectionString(),
            builder =>
            {
                builder.UseSetting("EngineSettings:Concurrency:MaxWorkers", "5");
                // No retries so workflows fail immediately on first error
                builder.UseSetting("EngineSettings:DefaultStepRetryStrategy:MaxRetries", "0");
            }
        );

    private static async Task<Guid> EnqueueWorkflow(
        EngineWebApplicationFactory<Program> factory,
        params StepRequest[] steps
    )
    {
        using var client = factory.CreateClient();

        var request = new WorkflowEnqueueRequest
        {
            Context = JsonSerializer.SerializeToElement(new { test = "resume" }),
            Workflows = [new WorkflowRequest { OperationId = "resume-test", Steps = steps }],
        };

        using var msg = new HttpRequestMessage(HttpMethod.Post, WorkflowsPath)
        {
            Content = JsonContent.Create(request),
        };
        msg.Headers.Add(WorkflowMetadataConstants.Headers.IdempotencyKey, $"idem-{Guid.NewGuid()}");

        var response = await client.SendAsync(msg);
        response.EnsureSuccessStatusCode();

        var body = await response.Content.ReadFromJsonAsync<WorkflowEnqueueResponse.Accepted>();
        Assert.NotNull(body);

        return body.Workflows.Single().DatabaseId;
    }

    /// <summary>
    /// Enqueues a single workflow depending on an already-persisted workflow by database ID.
    /// </summary>
    private Task<Guid> EnqueueDependentWorkflow(HttpClient client, Guid dependsOnId, string path) =>
        EnqueueSingle(
            client,
            new WorkflowRequest
            {
                OperationId = "successor-op",
                Steps = [CreateWebhookStep(path)],
                DependsOn = [dependsOnId.ToString()],
            }
        );

    private static async Task<Guid> EnqueueSingle(HttpClient client, WorkflowRequest workflow)
    {
        var request = new WorkflowEnqueueRequest
        {
            Context = JsonSerializer.SerializeToElement(new { test = "resume-successor" }),
            Workflows = [workflow],
        };

        using var msg = new HttpRequestMessage(HttpMethod.Post, WorkflowsPath)
        {
            Content = JsonContent.Create(request),
        };
        msg.Headers.Add(WorkflowMetadataConstants.Headers.IdempotencyKey, $"idem-{Guid.NewGuid()}");

        var response = await client.SendAsync(msg, TestContext.Current.CancellationToken);
        response.EnsureSuccessStatusCode();

        var body = await response.Content.ReadFromJsonAsync<WorkflowEnqueueResponse.Accepted>(
            TestContext.Current.CancellationToken
        );
        Assert.NotNull(body);

        return body.Workflows.Single().DatabaseId;
    }

    /// <summary>
    /// Polls the in-memory <see cref="Core.InFlightTracker"/> until the specified step
    /// reaches <see cref="PersistentItemStatus.Processing"/> status.
    /// </summary>
    private static async Task WaitForStepProcessing(
        EngineWebApplicationFactory<Program> factory,
        Guid workflowId,
        int stepIndex = 0,
        TimeSpan? timeout = null
    )
    {
        var tracker = factory.Services.GetRequiredService<WorkflowEngine.Core.InFlightTracker>();
        using var cts = new CancellationTokenSource(timeout ?? TimeSpan.FromSeconds(15));

        while (true)
        {
            cts.Token.ThrowIfCancellationRequested();

            if (
                tracker.TryGetWorkflow(workflowId, out var workflow)
                && workflow!.Steps.Count > stepIndex
                && workflow.Steps[stepIndex].Status == PersistentItemStatus.Processing
            )
                return;

            await Task.Delay(25, cts.Token);
        }
    }

    /// <summary>
    /// Polls the database until the workflow reaches the expected terminal status.
    /// </summary>
    private async Task WaitForTerminalStatus(
        Guid workflowId,
        PersistentItemStatus expectedStatus,
        TimeSpan? timeout = null
    )
    {
        using var cts = new CancellationTokenSource(timeout ?? TimeSpan.FromSeconds(15));
        while (true)
        {
            cts.Token.ThrowIfCancellationRequested();

            await using var context = CreateDbContext();
            var status = await context
                .Workflows.Where(w => w.Id == workflowId)
                .Select(w => w.Status)
                .SingleOrDefaultAsync(cts.Token);

            if (status == expectedStatus)
                return;

            await Task.Delay(50, cts.Token);
        }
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
    /// Runs an action once, right before the processor loads the workflows it has just claimed, with their
    /// dependencies: the statement after the claiming UPDATE in <c>FetchAndLockWorkflows</c>.
    /// </summary>
    private sealed class ClaimLoadHook : DbCommandInterceptor
    {
        private Func<Task>? _action;
        private Guid _notLoading;

        public TaskCompletionSource Fired { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public void Arm(Guid notLoading, Func<Task> action)
        {
            _notLoading = notLoading;
            Volatile.Write(ref _action, action);
        }

        public override async ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command,
            CommandEventData eventData,
            InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default
        )
        {
            if (IsClaimLoad(command) && Interlocked.Exchange(ref _action, null) is { } action)
            {
                try
                {
                    await action();
                    Fired.TrySetResult();
                }
                catch (Exception ex)
                {
                    Fired.TrySetException(ex);
                }
            }

            return await base.ReaderExecutingAsync(command, eventData, result, cancellationToken);
        }

        // The load selects whole workflow rows by a list of ids; the claim is the statement with SKIP LOCKED.
        private bool IsClaimLoad(DbCommand command) =>
            Volatile.Read(ref _action) is not null
            && command.CommandText.Contains("engine.workflows", StringComparison.Ordinal)
            && command.CommandText.Contains("lease_token", StringComparison.Ordinal)
            && !command.CommandText.Contains("SKIP LOCKED", StringComparison.Ordinal)
            && command
                .Parameters.Cast<DbParameter>()
                .Any(p => p.Value is IEnumerable<Guid> ids && ids.Any() && !ids.Contains(_notLoading));
    }
}
