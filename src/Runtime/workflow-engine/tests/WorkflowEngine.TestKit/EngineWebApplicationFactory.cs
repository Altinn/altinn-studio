using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using WorkflowEngine.Models;

namespace WorkflowEngine.TestKit;

/// <summary>
/// WebApplicationFactory that runs the real <c>Program.cs</c> entry point from
/// <typeparamref name="TProgram"/>'s assembly and layers test configuration on top.
/// <para>
/// <typeparamref name="TProgram"/> must be a class from the target application assembly
/// (e.g. the implicit <c>Program</c> from top-level statements with <c>public partial class Program;</c>).
/// The factory uses <see cref="ConfigureWebHost"/> to inject test-specific settings
/// (connection strings, engine settings) without modifying the real application composition.
/// </para>
/// </summary>
public sealed class EngineWebApplicationFactory<TProgram> : WebApplicationFactory<TProgram>
    where TProgram : class
{
    private readonly string _dbConnectionString;
    private readonly Action<IWebHostBuilder>? _configureWebHost;

    public EngineWebApplicationFactory(string dbConnectionString, Action<IWebHostBuilder>? configureWebHost = null)
    {
        _dbConnectionString = dbConnectionString;
        _configureWebHost = configureWebHost;
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Development");

        // Defaults go in through UseSetting so that a test's own UseSetting, applied after them, wins. An app
        // configuration layer would outrank every UseSetting call.
        builder.UseSetting("EngineSettings:Concurrency:MaxWorkers", "10");
        builder.UseSetting("EngineSettings:DefaultStepRetryStrategy:BackoffType", "Constant");
        builder.UseSetting("EngineSettings:DefaultStepRetryStrategy:BaseInterval", "00:00:00.100");
        builder.UseSetting("EngineSettings:DefaultStepRetryStrategy:MaxRetries", "3");
        builder.UseSetting("EngineSettings:DatabaseRetryStrategy:BackoffType", "Constant");
        builder.UseSetting("EngineSettings:DatabaseRetryStrategy:BaseInterval", "00:00:00.100");
        builder.UseSetting("EngineSettings:DatabaseRetryStrategy:MaxRetries", "1");

        // Override the connection string registered by Program.cs (from appsettings.json)
        // with the test container's connection string.
        builder.ConfigureServices(services =>
        {
            var existing = services.FirstOrDefault(d => d.ServiceType == typeof(EngineConnectionString));
            if (existing != null)
                services.Remove(existing);
            services.AddSingleton(new EngineConnectionString(_dbConnectionString));

            services.AddExceptionHandler<DiagnosticExceptionHandler>();
            services.AddSingleton(TelemetryCollector.LoggerProvider);
        });

        _configureWebHost?.Invoke(builder);
    }
}
