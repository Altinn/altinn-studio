using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Npgsql;
using Testcontainers.PostgreSql;
using WorkflowEngine.Data;
using WorkflowEngine.Data.Context;
using WorkflowEngine.Data.Repository;
using WorkflowEngine.Data.Services;
using WorkflowEngine.Models;
using WorkflowEngine.Resilience;
using WorkflowEngine.TestKit;

namespace WorkflowEngine.Repository.Tests.Fixtures;

public sealed class PostgresFixture : IAsyncLifetime, IEngineDatabaseFixture
{
    // The notification queue is the smallest PostgreSQL allows, so that a test can fill it.
    private readonly PostgreSqlContainer _container = new PostgreSqlBuilder("postgres:18")
        .WithCommand("-c", "max_notify_queue_pages=64")
        .Build();
    private readonly ConcurrencyLimiter _limiter = new(50, 50, 5);
    private readonly List<IDisposable> _disposables = [];
    private NpgsqlDataSource? _dataSource;
    private PooledDbContextFactory<EngineDbContext>? _contextFactory;

    private readonly IOptions<EngineSettings> _settings = Options.Create(
        new EngineSettings
        {
            DefaultStepCommandTimeout = TimeSpan.FromSeconds(30),
            MaxStepCommandTimeout = TimeSpan.FromHours(2),
            DefaultStepRetryStrategy = RetryStrategy.None(),
            DatabaseCommandTimeout = TimeSpan.FromSeconds(30),
            DatabaseRetryStrategy = RetryStrategy.None(),
            MetricsCollectionInterval = TimeSpan.FromSeconds(5),
            MaxWorkflowsPerRequest = 100,
            MaxStepsPerWorkflow = 50,
            MaxLabels = 50,
            HeartbeatInterval = TimeSpan.FromSeconds(3),
            StaleWorkflowThreshold = TimeSpan.FromSeconds(15),
            MaxReclaimCount = 3,
            Concurrency = new ConcurrencySettings
            {
                MaxWorkers = 10,
                MaxDbOperations = 50,
                MaxHttpCalls = 50,
            },
        }
    );

    public string ConnectionString => _container.GetConnectionString();

    public string EngineConnectionString => ConnectionString;

    internal EngineSettings Settings => _settings.Value;

    /// <summary>
    /// The one connection pool everything this fixture builds shares: an <see cref="NpgsqlDataSource"/> owns
    /// a private pool that lives until disposed, and one per <c>CreateRepository</c> call exhausts the
    /// container's 100-connection limit — failing whichever test class happens to run last.
    /// </summary>
    private NpgsqlDataSource DataSource =>
        _dataSource ?? throw new InvalidOperationException("The fixture has not been initialized yet.");

    /// <summary>
    /// One context pool for the repositories <c>CreateRepository</c> builds, as the engine has one, so a repository
    /// method that breaks its context fails the calls after it. The pool keeps at most one idle context, so in a run
    /// of calls that don't overlap, each gets the context the one before it used. Overlapping calls use different
    /// contexts, and only one of those goes back to the pool.
    /// </summary>
    private PooledDbContextFactory<EngineDbContext> ContextFactory =>
        _contextFactory ?? throw new InvalidOperationException("The fixture has not been initialized yet.");

    public async ValueTask InitializeAsync()
    {
        await _container.StartAsync();

        var migrationService = new DbMigrationService(NullLogger<DbMigrationService>.Instance);
        await migrationService.Migrate(ConnectionString);

        _dataSource = NpgsqlDataSource.Create(ConnectionString);
        _contextFactory = new PooledDbContextFactory<EngineDbContext>(
            new DbContextOptionsBuilder<EngineDbContext>().UseNpgsql(_dataSource).Options,
            poolSize: 1
        );
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var d in _disposables)
            d.Dispose();
        _disposables.Clear();
        if (_dataSource is not null)
            await _dataSource.DisposeAsync();
        _limiter.Dispose();
        await _container.DisposeAsync();
    }

    /// <summary>Waits until <paramref name="waiter"/> waits on a lock that the backend <paramref name="pid"/> holds.</summary>
    internal async Task WaitUntilBlockedBy(int pid, Task waiter, CancellationToken ct)
    {
        await using var conn = await DataSource.OpenConnectionAsync(ct);
        await using var cmd = new NpgsqlCommand(
            "SELECT count(*) FROM pg_stat_activity WHERE @pid = ANY(pg_blocking_pids(pid))",
            conn
        );
        cmd.Parameters.AddWithValue("pid", pid);
        var deadline = DateTimeOffset.UtcNow.AddSeconds(10);
        while ((long)(await cmd.ExecuteScalarAsync(ct))! == 0)
        {
            if (waiter.IsCompleted)
            {
                await waiter;
                Assert.Fail("The task finished without waiting on the other connection's lock");
            }
            Assert.True(DateTimeOffset.UtcNow < deadline, "The task never waited on the other connection's lock");
            await Task.Delay(20, ct);
        }
    }

    internal EngineDbContext CreateDbContext()
    {
        var options = new DbContextOptionsBuilder<EngineDbContext>().UseNpgsql(ConnectionString).Options;

        return new EngineDbContext(options);
    }

    internal EngineRepository CreateRepository(TimeProvider? timeProvider = null)
    {
        var sqlBulkInserter = new SqlBulkInserter(ContextFactory);
        return new EngineRepository(
            DataSource,
            ContextFactory,
            _settings,
            _limiter,
            sqlBulkInserter,
            timeProvider ?? TimeProvider.System,
            NullLogger<EngineRepository>.Instance
        );
    }

    internal EngineRepository CreateRepository(IOptions<EngineSettings> settings)
    {
        var sqlBulkInserter = new SqlBulkInserter(ContextFactory);
        return new EngineRepository(
            DataSource,
            ContextFactory,
            settings,
            _limiter,
            sqlBulkInserter,
            TimeProvider.System,
            NullLogger<EngineRepository>.Instance
        );
    }

    /// <summary>A repository on connections of the caller's own, such as ones with different session settings.</summary>
    internal static EngineRepository CreateRepository(
        NpgsqlDataSource dataSource,
        IConcurrencyLimiter limiter,
        IOptions<EngineSettings> settings,
        TimeProvider? timeProvider = null
    )
    {
        var options = new DbContextOptionsBuilder<EngineDbContext>().UseNpgsql(dataSource).Options;
        var factory = new PooledDbContextFactory<EngineDbContext>(options);
        return new EngineRepository(
            dataSource,
            factory,
            settings,
            limiter,
            new SqlBulkInserter(factory),
            timeProvider ?? TimeProvider.System,
            NullLogger<EngineRepository>.Instance
        );
    }

    internal EngineRepository CreateRepositoryWithInterceptor(
        Microsoft.EntityFrameworkCore.Diagnostics.IInterceptor interceptor,
        IOptions<EngineSettings>? settings = null,
        TimeProvider? timeProvider = null
    )
    {
        var options = new DbContextOptionsBuilder<EngineDbContext>()
            .UseNpgsql(ConnectionString)
            .AddInterceptors(interceptor)
            .Options;
        var factory = new PooledDbContextFactory<EngineDbContext>(options);
        var sqlBulkInserter = new SqlBulkInserter(factory);
        return new EngineRepository(
            DataSource,
            factory,
            settings ?? _settings,
            _limiter,
            sqlBulkInserter,
            timeProvider ?? TimeProvider.System,
            NullLogger<EngineRepository>.Instance
        );
    }

    internal (NamespaceThrottleService Service, ThrottleStateView View) CreateThrottleService(
        IOptions<EngineSettings> settings
    )
    {
        var view = new ThrottleStateView(TimeProvider.System, settings);
        var service = new NamespaceThrottleService(
            NullLogger<NamespaceThrottleService>.Instance,
            TimeProvider.System,
            DataSource,
            settings,
            CreateRepository(settings),
            view
        );
        _disposables.Add(service);
        return (service, view);
    }

    internal DbMaintenanceService CreateMaintenanceService(TimeProvider? timeProvider = null)
    {
        var service = new DbMaintenanceService(
            NullLogger<DbMaintenanceService>.Instance,
            timeProvider ?? TimeProvider.System,
            DataSource,
            _settings,
            _limiter
        );
        _disposables.Add(service);
        return service;
    }

    internal async Task<Workflow?> GetWorkflow(Guid workflowId)
    {
        await using var context = CreateDbContext();
        var entity = await context
            .Workflows.Include(w => w.Steps)
            .Include(w => w.Dependencies)
            .Include(w => w.Links)
            .SingleOrDefaultAsync(w => w.Id == workflowId);

        return entity?.ToDomainModel();
    }

    internal async Task<Step?> GetStep(Guid stepId)
    {
        await using var context = CreateDbContext();
        var entity = await context.Steps.SingleOrDefaultAsync(s => s.Id == stepId);

        return entity?.ToDomainModel();
    }

    public async Task Reset()
    {
        await using var context = CreateDbContext();
        await context.Database.ExecuteSqlRawAsync(
            "TRUNCATE engine.workflows, engine.steps, engine.workflow_collections, engine.idempotency_keys, engine.mailboxes, engine.mailbox_deliveries, engine.mailbox_receivers, engine.namespace_throttles CASCADE"
        );
    }
}
