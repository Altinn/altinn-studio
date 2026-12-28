using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Testcontainers.PostgreSql;
using WorkflowEngine.Data.Services;
using WorkflowEngine.Models;
using WorkflowEngine.TestKit;

namespace WorkflowEngine.Integration.Tests;

public sealed class EngineWebApplicationFactoryTests : IAsyncLifetime, IEngineDatabaseFixture
{
    private readonly PostgreSqlContainer _postgres = new PostgreSqlBuilder("postgres:18").Build();

    public string EngineConnectionString => _postgres.GetConnectionString();

    public async ValueTask InitializeAsync()
    {
        await _postgres.StartAsync();
        await new DbMigrationService(NullLogger<DbMigrationService>.Instance).Migrate(_postgres.GetConnectionString());
    }

    public async ValueTask DisposeAsync() => await _postgres.DisposeAsync();

    [Fact]
    public void UseSetting_OverridesTheFactoryDefaults()
    {
        using var factory = new EngineWebApplicationFactory<Program>(
            _postgres.GetConnectionString(),
            builder =>
            {
                builder.UseSetting("EngineSettings:Concurrency:MaxWorkers", "3");
                builder.UseSetting("EngineSettings:DefaultStepRetryStrategy:MaxRetries", "0");
                builder.UseSetting("EngineSettings:DatabaseRetryStrategy:MaxRetries", "4");
            }
        );

        var settings = factory.Services.GetRequiredService<IOptions<EngineSettings>>().Value;

        Assert.Equal(3, settings.Concurrency.MaxWorkers);
        Assert.Equal(0, settings.DefaultStepRetryStrategy.MaxRetries);
        Assert.Equal(4, settings.DatabaseRetryStrategy.MaxRetries);
    }
}
