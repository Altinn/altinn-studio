using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;
using WorkflowEngine.Data.Constants;
using WorkflowEngine.Data.Context;
using WorkflowEngine.Models;
using WorkflowEngine.Repository.Tests.Fixtures;

namespace WorkflowEngine.Repository.Tests;

/// <summary>
/// Migrations that rewrite data, run over rows written before them. Each test migrates a database of its own on the
/// fixture's server, since the fixture's database is already at the latest migration.
/// </summary>
[Collection(PostgresCollection.Name)]
public sealed class MigrationTests(PostgresFixture fixture) : IAsyncLifetime
{
    private const int RetiredStatus = 7;

    public async ValueTask InitializeAsync() => await fixture.Reset();

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    [Fact]
    public async Task WorkflowInTheRetiredStatus_IsFailedAfterTheMigrations_WithItsUpdatedAtKept()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var database = await ScratchDatabase.Create(fixture.ConnectionString, ct);
        await using var context = database.CreateContext();
        var migrator = context.GetService<IMigrator>();
        await migrator.MigrateAsync("20261209220605_AddStepInterruptedAt", ct);
        var updatedAt = new DateTimeOffset(2026, 10, 1, 12, 0, 0, TimeSpan.Zero);
        var retired = await database.InsertWorkflow(RetiredStatus, updatedAt, ct);
        var completed = await database.InsertWorkflow((int)PersistentItemStatus.Completed, updatedAt, ct);

        await migrator.MigrateAsync(cancellationToken: ct);

        Assert.Equal(((int)PersistentItemStatus.Failed, updatedAt), await database.ReadWorkflow(retired, ct));
        Assert.Equal(((int)PersistentItemStatus.Completed, updatedAt), await database.ReadWorkflow(completed, ct));
    }

    /// <summary>A database created for one test on the fixture's server, and dropped after it.</summary>
    private sealed class ScratchDatabase : IAsyncDisposable
    {
        private readonly string _serverConnectionString;
        private readonly string _name;
        private readonly NpgsqlDataSource _dataSource;

        private ScratchDatabase(string serverConnectionString, string name)
        {
            _serverConnectionString = serverConnectionString;
            _name = name;
            _dataSource = NpgsqlDataSource.Create(
                new NpgsqlConnectionStringBuilder(serverConnectionString) { Database = name }.ConnectionString
            );
        }

        public static async Task<ScratchDatabase> Create(string serverConnectionString, CancellationToken ct)
        {
            var name = $"migration_{Guid.NewGuid():N}";
            await using (var server = NpgsqlDataSource.Create(serverConnectionString))
            await using (var cmd = server.CreateCommand($"CREATE DATABASE {name}"))
                await cmd.ExecuteNonQueryAsync(ct);

            return new ScratchDatabase(serverConnectionString, name);
        }

        /// <summary>A context with the options the engine migrates with.</summary>
        public EngineDbContext CreateContext() =>
            new(
                new DbContextOptionsBuilder<EngineDbContext>()
                    .UseNpgsql(_dataSource, o => o.MigrationsHistoryTable("__EFMigrationsHistory", SchemaNames.Engine))
                    .Options
            );

        public async Task<Guid> InsertWorkflow(int status, DateTimeOffset updatedAt, CancellationToken ct)
        {
            var id = Guid.NewGuid();
            await using var cmd = _dataSource.CreateCommand(
                """
                INSERT INTO engine.workflows
                    (id, operation_id, idempotency_key, namespace, status, created_at, updated_at, reclaim_count)
                VALUES (@id, 'test-op', @id::text, 'ttd', @status, @updatedAt, @updatedAt, 0)
                """
            );
            cmd.Parameters.Add(new NpgsqlParameter<Guid>("id", id));
            cmd.Parameters.Add(new NpgsqlParameter<int>("status", status));
            cmd.Parameters.Add(new NpgsqlParameter<DateTimeOffset>("updatedAt", updatedAt));
            await cmd.ExecuteNonQueryAsync(ct);
            return id;
        }

        public async Task<(int Status, DateTimeOffset UpdatedAt)> ReadWorkflow(Guid id, CancellationToken ct)
        {
            await using var cmd = _dataSource.CreateCommand(
                "SELECT status, updated_at FROM engine.workflows WHERE id = @id"
            );
            cmd.Parameters.Add(new NpgsqlParameter<Guid>("id", id));
            await using var reader = await cmd.ExecuteReaderAsync(ct);
            Assert.True(await reader.ReadAsync(ct));
            return (
                await reader.GetFieldValueAsync<int>(0, ct),
                await reader.GetFieldValueAsync<DateTimeOffset>(1, ct)
            );
        }

        public async ValueTask DisposeAsync()
        {
            await _dataSource.DisposeAsync();
            await using var server = NpgsqlDataSource.Create(_serverConnectionString);
            await using var cmd = server.CreateCommand($"DROP DATABASE {_name} WITH (FORCE)");
            await cmd.ExecuteNonQueryAsync();
        }
    }
}
