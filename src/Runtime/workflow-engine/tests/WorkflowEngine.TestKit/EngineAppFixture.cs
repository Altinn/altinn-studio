using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Testcontainers.PostgreSql;
using WireMock.RequestBuilders;
using WireMock.ResponseBuilders;
using WireMock.Server;
using WorkflowEngine.Data.Context;
using WorkflowEngine.Data.Repository;
using WorkflowEngine.Data.Services;

namespace WorkflowEngine.TestKit;

/// <summary>
/// Shared fixture that boots a real PostgreSQL container, an in-memory WireMock server,
/// and the full ASP.NET Core application (via WebApplicationFactory).
///
/// All tests within the same collection share one fixture instance;
/// each test calls <see cref="Reset"/> to restore a clean state.
/// </summary>
public abstract class EngineAppFixture : IAsyncLifetime, IEngineDatabaseFixture
{
    public const string DefaultOrg = "ttd";
    public const string DefaultApp = "e2e-tests";
    public const string DefaultPartyId = "50001";
    public static readonly Guid DefaultInstanceGuid = Guid.Parse("aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee");
    public const string DefaultCollectionKey = "cccccccc-cccc-cccc-cccc-cccccccccccc";

    private readonly PostgreSqlContainer _postgres = new PostgreSqlBuilder("postgres:18").Build();
    private int _wireMockPort;

    // Stored as IAsyncDisposable so we don't need the generic type parameter here
    private IAsyncDisposable _factory = null!;
    private Func<HttpClient> _createEngineClient = null!;
    private Func<DelegatingHandler[], HttpClient> _createEngineClientWithHandlers = null!;
    private IServiceProvider _services = null!;

    /// <inheritdoc/>
    public string EngineConnectionString => _postgres.GetConnectionString();

    /// <summary>
    /// Constructs a new <see cref="EngineDbContext"/> for the test database.
    /// </summary>
    internal EngineDbContext GetDbContext()
    {
        var options = new DbContextOptionsBuilder<EngineDbContext>().UseNpgsql(_postgres.GetConnectionString()).Options;
        return new EngineDbContext(options);
    }

    /// <summary>
    /// The live WireMock server, used to register stubs and inspect calls.
    /// WireMock logs WebSocket messages one side at a time. This fixture handles only HTTP
    /// callbacks, so every log entry has both a request and a response.
    /// </summary>
    public WireMockServer WireMock { get; private set; } = null!;

    /// <summary>
    /// Resets WireMock so the given paths answer 500 and everything else answers 200.
    /// </summary>
    /// <remarks>
    /// <see cref="SetupDefaultStub"/> registers its catch-all at the default priority, which beats
    /// any path stub added afterwards, so a test that wants a path to fail has to reset and put
    /// the catch-all back at the lowest precedence itself. This is that dance in one place:
    /// a hand-rolled copy that forgets the priority makes its failing stub lose silently, and the
    /// test then times out in <see cref="WaitForWorkflowStatus"/> instead of failing on the assertion.
    /// </remarks>
    public void FailPaths(params string[] paths)
    {
        WireMock.Reset();
        foreach (var path in paths)
        {
            WireMock
                .Given(Request.Create().WithPath(path).UsingAnyMethod())
                .AtPriority(1)
                .RespondWith(Response.Create().WithStatusCode(500));
        }
        // Lower priority values win, so the catch-all sits at the lowest precedence.
        WireMock
            .Given(Request.Create().UsingAnyMethod())
            .AtPriority(int.MaxValue)
            .RespondWith(Response.Create().WithStatusCode(200));
    }

    /// <summary>
    /// Creates an <see cref="HttpClient"/> pointing to the locally running engine.
    /// </summary>
    public HttpClient CreateEngineClient() => _createEngineClient();

    /// <summary>
    /// Creates an <see cref="HttpClient"/> with additional <see cref="DelegatingHandler"/>s
    /// in the pipeline (e.g. <see cref="HttpExchangeRecorder"/> for capturing HTTP exchanges).
    /// </summary>
    public HttpClient CreateEngineClient(params DelegatingHandler[] handlers) =>
        _createEngineClientWithHandlers(handlers);

    /// <summary>
    /// Provides access to the engine's service provider.
    /// </summary>
    public IServiceProvider Services => _services;

    /// <summary>
    /// Creates and returns the <see cref="WebApplicationFactory{TEntryPoint}"/> for the test host.
    /// Called once during <see cref="InitializeAsync"/>.
    /// </summary>
    protected abstract (
        IAsyncDisposable Factory,
        Func<HttpClient> CreateEngineClient,
        Func<DelegatingHandler[], HttpClient> CreateEngineClientWithHandlers,
        IServiceProvider Services
    ) CreateFactory(string connectionString);

    /// <summary>
    /// Called when fixture is created.
    /// </summary>
    public async ValueTask InitializeAsync()
    {
        await _postgres.StartAsync();
        var migrationService = new DbMigrationService(NullLogger<DbMigrationService>.Instance);
        await migrationService.Migrate(_postgres.GetConnectionString());

        WireMock = WireMockServer.Start();
        _wireMockPort = WireMock.Port;
        SetupDefaultStub();

        var (factory, createEngineClient, createEngineClientWithHandlers, services) = CreateFactory(
            _postgres.GetConnectionString()
        );
        _factory = factory;
        _createEngineClient = createEngineClient;
        _createEngineClientWithHandlers = createEngineClientWithHandlers;
        _services = services;
    }

    /// <summary>
    /// Called when fixture is disposed.
    /// </summary>
    public async ValueTask DisposeAsync()
    {
        GC.SuppressFinalize(this);
        WireMock.Stop();
        WireMock.Dispose();
        await _factory.DisposeAsync();
        await _postgres.DisposeAsync();
    }

    /// <summary>
    /// Resets both WireMock (back to the default catch-all 200 stub) and the database
    /// (all workflow state rows truncated). Called at the start of every test.
    /// </summary>
    public virtual async Task Reset()
    {
        // Stop and dispose WireMock server. This may or may not fail in-flight pending requests.
        WireMock.Stop();
        WireMock.Dispose();

        // Wait for the engine background service to drain in-flight work so the TRUNCATE does
        // not race with an active DB transaction, which would cause a deadlock.
        await WaitForDbIdle();

        await using var context = GetDbContext();
        await context.Database.ExecuteSqlRawAsync(
            "TRUNCATE engine.workflows, engine.steps, engine.workflow_collections, engine.idempotency_keys, engine.mailboxes, engine.mailbox_deliveries, engine.mailbox_receivers, engine.namespace_throttles CASCADE"
        );

        // Start a fresh instance of WireMock, recycling the port (which has already been sent to the factory)
        WireMock = WireMockServer.Start(port: _wireMockPort);
        SetupDefaultStub();
    }

    /// <summary>
    /// Polls until no workflow can be claimed by the fetch gate, or until <paramref name="timeout"/>
    /// elapses. Runnable workflows indicate the engine still holds (or is about to take) DB
    /// transactions that would deadlock a concurrent TRUNCATE.
    /// <para>
    /// Deliberately narrower than "active": a workflow parked behind a future <c>BackoffUntil</c> —
    /// a requeued step waiting out its retry backoff, or a deferred step in <c>Waiting</c> — holds no
    /// lease and no transaction, so it cannot race the TRUNCATE. Waiting for those to drain would
    /// also never succeed, since nothing wakes them before their timer: a test that parks a step for
    /// ten minutes would burn the whole timeout and then fail the next test's Reset.
    /// </para>
    /// </summary>
    private async Task WaitForDbIdle(TimeSpan? timeout = null)
    {
        var effectiveTimeout = timeout ?? TimeSpan.FromSeconds(30);
        using var cts = new CancellationTokenSource(effectiveTimeout);

        try
        {
            while (!cts.IsCancellationRequested)
            {
                var repo = Services.GetRequiredService<IEngineRepository>();
                var runnableWorkflows = await repo.CountRunnableWorkflows(cts.Token);

                if (runnableWorkflows == 0)
                    return;

                await Task.Delay(100, cts.Token);
            }

            // Guard against the narrow race where the token fires between Task.Delay
            // returning and the next loop-condition check, which would otherwise let
            // Reset proceed with active workflows still holding transactions.
            cts.Token.ThrowIfCancellationRequested();
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested)
        {
            var options = new DbContextOptionsBuilder<EngineDbContext>()
                .UseNpgsql(_postgres.GetConnectionString())
                .Options;
            string details;
            try
            {
                using var diagnosticsCts = new CancellationTokenSource(TimeSpan.FromSeconds(2));
                await using var context = new EngineDbContext(options);
                var stuckWorkflows = await context
                    .GetActiveWorkflows(includeDependencies: false, includeLinks: false)
                    .AsNoTracking()
                    .OrderBy(wf => wf.Id)
                    .Take(100)
                    .Select(wf => new
                    {
                        wf.Id,
                        wf.OperationId,
                        wf.Status,
                        wf.StartAt,
                        wf.BackoffUntil,
                    })
                    .ToListAsync(diagnosticsCts.Token);

                details = string.Join(
                    "; ",
                    stuckWorkflows.Select(wf =>
                        $"{wf.Id} ({wf.OperationId}) status={wf.Status} startAt={wf.StartAt:O} backoffUntil={wf.BackoffUntil:O}"
                    )
                );
            }
            catch (OperationCanceledException)
            {
                details = "Timed out while collecting active workflow diagnostics.";
            }

            throw new TimeoutException(
                $"Timed out after {effectiveTimeout.TotalSeconds:0}s waiting for the engine database to become idle. Active workflows: {details}"
            );
        }
    }

    /// <summary>
    /// Registers a catch-all stub that returns HTTP 200 for every request.
    /// Applied automatically in <see cref="Reset"/>; re-apply it after calling
    /// <see cref="WireMockServer.Reset"/> inside a specific test.
    /// </summary>
    public void SetupDefaultStub() =>
        WireMock.Given(Request.Create().UsingAnyMethod()).RespondWith(Response.Create().WithStatusCode(200));
}

/// <summary>
/// Generic fixture that creates an <see cref="EngineWebApplicationFactory{TProgram}"/>
/// for the specified <typeparamref name="TProgram"/>.
/// <para>
/// Runs the real <c>Program.cs</c> entry point from <typeparamref name="TProgram"/>'s assembly
/// and layers test-specific configuration on top via <see cref="ConfigureWebHost"/>.
/// Connection strings and engine settings are injected automatically by the factory.
/// </para>
/// </summary>
public class EngineAppFixture<TProgram> : EngineAppFixture
    where TProgram : class
{
    /// <summary>
    /// Called during factory creation to layer test-specific configuration on top of
    /// the real application (e.g. WireMock endpoints). Connection strings and engine
    /// settings are already injected by the factory.
    /// WireMock is already started at this point.
    /// </summary>
    protected virtual void ConfigureWebHost(IWebHostBuilder builder) { }

    protected override (
        IAsyncDisposable Factory,
        Func<HttpClient> CreateEngineClient,
        Func<DelegatingHandler[], HttpClient> CreateEngineClientWithHandlers,
        IServiceProvider Services
    ) CreateFactory(string connectionString)
    {
        var factory = new EngineWebApplicationFactory<TProgram>(connectionString, ConfigureWebHost);

        // Accessing Server triggers ConfigureWebHost -> app startup.
        _ = factory.Server;

        return (factory, factory.CreateClient, factory.CreateDefaultClient, factory.Services);
    }
}
