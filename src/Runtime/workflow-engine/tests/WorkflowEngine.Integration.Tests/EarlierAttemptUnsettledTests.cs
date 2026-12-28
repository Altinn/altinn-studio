using System.Linq.Expressions;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Testcontainers.PostgreSql;
using WorkflowEngine.Data.Context;
using WorkflowEngine.Data.Entities;
using WorkflowEngine.Data.Services;
using WorkflowEngine.Models;
using WorkflowEngine.TestApp;
using WorkflowEngine.TestKit;

namespace WorkflowEngine.Integration.Tests;

/// <summary>
/// What <see cref="CommandExecutionContext.EarlierAttemptUnsettled"/> each attempt of a step is given, on every path
/// that runs a step again. Each test creates its own engine host, since some stop it or run two.
/// </summary>
public sealed class EarlierAttemptUnsettledTests : IAsyncLifetime, IEngineDatabaseFixture
{
    private const string TestNamespace = "ttd:earlier-attempt-tests";

    private static readonly RetryStrategy _quickRetry = RetryStrategy.Constant(
        TimeSpan.FromMilliseconds(100),
        maxRetries: 5
    );

    private static string WorkflowsPath => $"/api/v1/{Uri.EscapeDataString(TestNamespace)}/workflows";

    private readonly PostgreSqlContainer _postgres = new PostgreSqlBuilder("postgres:18").Build();

    public string EngineConnectionString => _postgres.GetConnectionString();

    public async ValueTask InitializeAsync()
    {
        await _postgres.StartAsync();
        await new DbMigrationService(NullLogger<DbMigrationService>.Instance).Migrate(_postgres.GetConnectionString());
    }

    public async ValueTask DisposeAsync() => await _postgres.DisposeAsync();

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RetryAfterAFailedAttempt_IsFlaggedUntilTheStepCompletes(bool attemptTimesOut)
    {
        var key = NewKey();
        await using var factory = CreateFactory();
        using var client = factory.CreateClient();

        var id = await Enqueue(
            client,
            ScriptedStep(
                key,
                _quickRetry,
                maxExecutionTime: attemptTimesOut ? TimeSpan.FromMilliseconds(500) : null,
                attemptTimesOut ? ScriptedOutcome.Hang : ScriptedOutcome.Fail,
                ScriptedOutcome.Defer,
                ScriptedOutcome.Succeed
            )
        );

        await WaitForStatus(id, PersistentItemStatus.Completed);
        Assert.Equal([false, true, true], ScriptedCommand.EarlierAttemptUnsettledFlags(key));
    }

    [Fact]
    public async Task ReExecutionAfterADeferral_OfAStepThatNeverFailed_IsNotFlagged()
    {
        var key = NewKey();
        await using var factory = CreateFactory();
        using var client = factory.CreateClient();

        var id = await Enqueue(client, ScriptedStep(key, _quickRetry, ScriptedOutcome.Defer, ScriptedOutcome.Succeed));

        await WaitForStatus(id, PersistentItemStatus.Completed);
        Assert.Equal([false, false], ScriptedCommand.EarlierAttemptUnsettledFlags(key));
    }

    [Fact]
    public async Task RunAfterAShutdownMidStep_IsFlaggedUntilTheStepCompletes()
    {
        var key = NewKey();
        Guid id;
        await using (var first = CreateFactory())
        {
            using var client = first.CreateClient();
            id = await Enqueue(
                client,
                ScriptedStep(key, _quickRetry, ScriptedOutcome.Hang, ScriptedOutcome.Defer, ScriptedOutcome.Succeed)
            );
            await WaitForAttempts(key, 1);

            await first.Services.GetRequiredService<IHost>().StopAsync(TestContext.Current.CancellationToken);
            await WaitForStatus(id, PersistentItemStatus.Requeued);
        }

        await using var second = CreateFactory();
        _ = second.Services;

        await WaitForStatus(id, PersistentItemStatus.Completed);
        Assert.Equal([false, true, true], ScriptedCommand.EarlierAttemptUnsettledFlags(key));
        Assert.Equal(0, await ReadStep(id, s => s.RequeueCount));
        Assert.Null(await ReadStep(id, s => s.ErrorHistory));
    }

    [Fact]
    public async Task RunAfterAReclaim_IsFlaggedUntilTheStepCompletes()
    {
        var key = NewKey();
        Guid id;
        await using (var crashed = CreateFactory(sweeps: false))
        {
            using var client = crashed.CreateClient();
            id = await Enqueue(
                client,
                ScriptedStep(key, _quickRetry, ScriptedOutcome.Hang, ScriptedOutcome.Defer, ScriptedOutcome.Succeed)
            );
            await WaitForAttempts(key, 1);
            await AbandonTheLease(id);
        }

        await using var survivor = CreateFactory();
        _ = survivor.Services;

        await WaitForStatus(id, PersistentItemStatus.Completed);
        Assert.Equal([false, true, true], ScriptedCommand.EarlierAttemptUnsettledFlags(key));
        Assert.NotNull(await ReadStep(id, s => s.InterruptedAt));
    }

    [Fact]
    public async Task LaterStepAfterAReclaimedStep_IsNotFlagged()
    {
        var first = NewKey();
        var second = NewKey();
        Guid id;
        await using (var crashed = CreateFactory(sweeps: false))
        {
            using var client = crashed.CreateClient();
            id = await Enqueue(
                client,
                ScriptedStep(first, _quickRetry, ScriptedOutcome.Hang, ScriptedOutcome.Succeed),
                ScriptedStep(second, _quickRetry, ScriptedOutcome.Succeed)
            );
            await WaitForAttempts(first, 1);
            await AbandonTheLease(id);
        }

        await using var survivor = CreateFactory();
        _ = survivor.Services;

        await WaitForStatus(id, PersistentItemStatus.Completed);
        Assert.Equal([false, true], ScriptedCommand.EarlierAttemptUnsettledFlags(first));
        Assert.Equal([false], ScriptedCommand.EarlierAttemptUnsettledFlags(second));
    }

    [Fact]
    public async Task RunAfterAResumeOfAFailedStep_IsFlaggedUntilTheStepCompletes()
    {
        var key = NewKey();
        await using var factory = CreateFactory();
        using var client = factory.CreateClient();

        var id = await Enqueue(
            client,
            ScriptedStep(
                key,
                RetryStrategy.None(),
                ScriptedOutcome.Fail,
                ScriptedOutcome.Defer,
                ScriptedOutcome.Succeed
            )
        );
        await WaitForStatus(id, PersistentItemStatus.Failed);
        await Post(client, $"{id}/resume?cascade=false");

        await WaitForStatus(id, PersistentItemStatus.Completed);
        Assert.Equal([false, true, true], ScriptedCommand.EarlierAttemptUnsettledFlags(key));
    }

    [Fact]
    public async Task RunAfterACancellationMidStepAndAResume_IsFlaggedUntilTheStepCompletes()
    {
        var key = NewKey();
        await using var factory = CreateFactory();
        using var client = factory.CreateClient();

        var id = await Enqueue(
            client,
            ScriptedStep(key, _quickRetry, ScriptedOutcome.Hang, ScriptedOutcome.Defer, ScriptedOutcome.Succeed)
        );
        await WaitForAttempts(key, 1);
        await Post(client, $"{id}/cancel");
        await WaitForStatus(id, PersistentItemStatus.Canceled);
        await Post(client, $"{id}/resume?cascade=false");

        await WaitForStatus(id, PersistentItemStatus.Completed);
        Assert.Equal([false, true, true], ScriptedCommand.EarlierAttemptUnsettledFlags(key));
        Assert.Null(await ReadStep(id, s => s.ErrorHistory));
    }

    [Fact]
    public async Task RunAfterAReclaimThenTheMigrationFailingItsAbandonedDependencyAndTheRecoverySweep_IsFlagged()
    {
        // The previous version let a dependent run while its dependency was Abandoned, and RemoveAbandonedStatus
        // rewrites that dependency to Failed. A dependent whose attempt was in flight then is condemned on its next
        // claim, after its step ran, and the recovery sweep puts it back once the dependency completes.
        var dependencyKey = NewKey();
        var dependentKey = NewKey();
        Guid dependencyId;
        Guid dependentId;
        await using (var crashed = CreateFactory(sweeps: false))
        {
            using var client = crashed.CreateClient();
            dependencyId = await Enqueue(
                client,
                ScriptedStep(dependencyKey, RetryStrategy.None(), ScriptedOutcome.Fail, ScriptedOutcome.Succeed)
            );
            await WaitForStatus(dependencyId, PersistentItemStatus.Failed);
            // Abandoned as the previous version's claim read it: finished, and condemning nothing.
            await SetStatus(dependencyId, PersistentItemStatus.Completed);

            dependentId = await Enqueue(
                client,
                dependsOn: dependencyId,
                ScriptedStep(dependentKey, _quickRetry, ScriptedOutcome.Hang, ScriptedOutcome.Succeed)
            );
            await WaitForAttempts(dependentKey, 1);
            // The migration's rewrite of 7.
            await SetStatus(dependencyId, PersistentItemStatus.Failed);
            await AbandonTheLease(dependentId);
        }

        await using var survivor = CreateFactory();
        using var survivorClient = survivor.CreateClient();
        await WaitForStatus(dependentId, PersistentItemStatus.DependencyFailed);

        await Post(survivorClient, $"{dependencyId}/resume?cascade=false");

        await WaitForStatus(dependentId, PersistentItemStatus.Completed);
        Assert.Equal([false, true], ScriptedCommand.EarlierAttemptUnsettledFlags(dependentKey));
        Assert.NotNull(await ReadStep(dependentId, s => s.InterruptedAt));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FirstRunOfAStepAfterTheWorkflowWasCondemnedBeforeItRan_IsNotFlagged(bool resumedByTheCaller)
    {
        var dependencyKey = NewKey();
        var dependentKey = NewKey();
        await using var factory = CreateFactory();
        using var client = factory.CreateClient();

        var dependencyId = await Enqueue(
            client,
            ScriptedStep(dependencyKey, RetryStrategy.None(), ScriptedOutcome.Fail, ScriptedOutcome.Succeed)
        );
        var dependentId = await Enqueue(
            client,
            dependsOn: dependencyId,
            ScriptedStep(dependentKey, _quickRetry, ScriptedOutcome.Succeed)
        );
        await WaitForStatus(dependentId, PersistentItemStatus.DependencyFailed);

        // A cascading resume puts the dependent back with its dependency; otherwise the recovery sweep does.
        await Post(client, $"{dependencyId}/resume?cascade={(resumedByTheCaller ? "true" : "false")}");

        await WaitForStatus(dependentId, PersistentItemStatus.Completed);
        Assert.Equal([false], ScriptedCommand.EarlierAttemptUnsettledFlags(dependentKey));
    }

    // What a dead worker leaves behind: a Processing row with a stale heartbeat and a lease no live worker holds, so
    // this host's own write-back on the way down is refused.
    private async Task AbandonTheLease(Guid workflowId)
    {
        await using var context = CreateDbContext();
        await context.Database.ExecuteSqlAsync(
            $"UPDATE engine.workflows SET heartbeat_at = now() - interval '1 hour', lease_token = gen_random_uuid() WHERE id = {workflowId}",
            TestContext.Current.CancellationToken
        );
    }

    private async Task SetStatus(Guid workflowId, PersistentItemStatus status)
    {
        await using var context = CreateDbContext();
        await context.Database.ExecuteSqlAsync(
            $"UPDATE engine.workflows SET status = {(int)status} WHERE id = {workflowId}",
            TestContext.Current.CancellationToken
        );
    }

    private static string NewKey() => Guid.NewGuid().ToString("N");

    private static StepRequest ScriptedStep(
        string key,
        RetryStrategy retryStrategy,
        params ScriptedOutcome[] outcomes
    ) => ScriptedStep(key, retryStrategy, maxExecutionTime: null, outcomes);

    private static StepRequest ScriptedStep(
        string key,
        RetryStrategy retryStrategy,
        TimeSpan? maxExecutionTime,
        params ScriptedOutcome[] outcomes
    ) =>
        new()
        {
            OperationId = $"script-{key}",
            Command = CommandDefinition.Create(
                "test-script",
                new ScriptedCommandData { Key = key, Outcomes = outcomes },
                maxExecutionTime: maxExecutionTime
            ),
            RetryStrategy = retryStrategy,
        };

    /// <summary>
    /// Without <paramref name="sweeps"/> the host keeps the default maintenance interval, so it cannot reclaim the
    /// workflow it is still running.
    /// </summary>
    private EngineWebApplicationFactory<Program> CreateFactory(bool sweeps = true) =>
        new(
            _postgres.GetConnectionString(),
            builder =>
            {
                if (sweeps)
                    builder.UseSetting("EngineSettings:MaintenanceInterval", "00:00:00.2500000");
            }
        );

    private static Task<Guid> Enqueue(HttpClient client, params StepRequest[] steps) =>
        Enqueue(client, dependsOn: null, steps);

    private static async Task<Guid> Enqueue(HttpClient client, Guid? dependsOn, params StepRequest[] steps)
    {
        var request = new WorkflowEnqueueRequest
        {
            Context = JsonSerializer.SerializeToElement(new { test = "earlier-attempt" }),
            Workflows =
            [
                new WorkflowRequest
                {
                    OperationId = "earlier-attempt-op",
                    Steps = steps,
                    DependsOn = dependsOn is { } id ? [id.ToString()] : null,
                },
            ],
        };

        using var msg = new HttpRequestMessage(HttpMethod.Post, WorkflowsPath)
        {
            Content = JsonContent.Create(request),
        };
        msg.Headers.Add(WorkflowMetadataConstants.Headers.IdempotencyKey, $"idem-{Guid.NewGuid()}");

        using var response = await client.SendAsync(msg, TestContext.Current.CancellationToken);
        response.EnsureSuccessStatusCode();
        var body = await response.Content.ReadFromJsonAsync<WorkflowEnqueueResponse.Accepted>(
            TestContext.Current.CancellationToken
        );
        Assert.NotNull(body);
        return body.Workflows.Single().DatabaseId;
    }

    private static async Task Post(HttpClient client, string path)
    {
        using var response = await client.PostAsync(
            $"{WorkflowsPath}/{path}",
            content: null,
            TestContext.Current.CancellationToken
        );
        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
    }

    private static async Task WaitForAttempts(string key, int count)
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        while (ScriptedCommand.EarlierAttemptUnsettledFlags(key).Count < count)
            await Task.Delay(25, cts.Token);
    }

    private async Task WaitForStatus(Guid workflowId, PersistentItemStatus expected)
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        while (await ReadWorkflow(workflowId, w => w.Status) != expected)
            await Task.Delay(50, cts.Token);
    }

    private async Task<T> ReadWorkflow<T>(Guid workflowId, Expression<Func<WorkflowEntity, T>> select)
    {
        await using var context = CreateDbContext();
        return await context
            .Workflows.Where(w => w.Id == workflowId)
            .Select(select)
            .SingleAsync(TestContext.Current.CancellationToken);
    }

    private async Task<T> ReadStep<T>(Guid workflowId, Expression<Func<StepEntity, T>> select)
    {
        await using var context = CreateDbContext();
        return await context
            .Steps.Where(s => s.JobId == workflowId)
            .Select(select)
            .SingleAsync(TestContext.Current.CancellationToken);
    }

    private EngineDbContext CreateDbContext()
    {
        var options = new DbContextOptionsBuilder<EngineDbContext>().UseNpgsql(_postgres.GetConnectionString()).Options;
        return new EngineDbContext(options);
    }
}
