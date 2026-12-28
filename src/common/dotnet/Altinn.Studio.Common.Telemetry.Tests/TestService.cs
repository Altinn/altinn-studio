using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using OpenTelemetry;
using OpenTelemetry.Logs;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;

namespace Altinn.Studio.Common.Telemetry.Tests;

/// <summary>
/// A running host with the shared setup and in-memory exporters, as a service would have it.
/// </summary>
internal sealed class TestService : IAsyncDisposable
{
    public const string InstrumentationName = "Altinn.Studio.Common.Telemetry.Tests";

    public static readonly ActivitySource Source = new(InstrumentationName);

    private readonly WebApplication _app;

    private TestService(WebApplication app, Exported exported)
    {
        _app = app;
        Spans = exported.Spans;
        Metrics = exported.Metrics;
        Logs = exported.Logs;
    }

    public Uri Url => new(_app.Urls.First());

    public IServiceProvider Services => _app.Services;

    public ExportedItems<Activity> Spans { get; }

    public ExportedItems<Metric> Metrics { get; }

    public ExportedItems<LogRecord> Logs { get; }

    public static async Task<TestService> StartAsync(
        Func<AltinnStudioOpenTelemetryOptions, AltinnStudioOpenTelemetryOptions>? options = null,
        IDictionary<string, string?>? configuration = null,
        Action<OpenTelemetryBuilder>? configureOpenTelemetry = null,
        Action<WebApplication>? configureApp = null,
        Action<IServiceCollection>? configureServices = null
    )
    {
        WebApplicationBuilder builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();
        builder.Logging.SetMinimumLevel(LogLevel.Debug);
        if (configuration is not null)
        {
            builder.Configuration.AddInMemoryCollection(configuration);
        }

        configureServices?.Invoke(builder.Services);

        var defaults = new AltinnStudioOpenTelemetryOptions
        {
            InstrumentationName = InstrumentationName,
            ServiceAssembly = typeof(TestService).Assembly,
            DefaultServiceName = "test-service",
        };
        OpenTelemetryBuilder openTelemetry = builder.Services.AddAltinnStudioOpenTelemetry(
            builder.Configuration,
            options?.Invoke(defaults) ?? defaults
        );
        configureOpenTelemetry?.Invoke(openTelemetry);

        var exported = new Exported();
        builder.Services.ConfigureOpenTelemetryTracerProvider(tracing => tracing.AddInMemoryExporter(exported.Spans));
        builder.Services.ConfigureOpenTelemetryMeterProvider(metrics => metrics.AddInMemoryExporter(exported.Metrics));
        builder.Services.ConfigureOpenTelemetryLoggerProvider(logging => logging.AddInMemoryExporter(exported.Logs));

        WebApplication app = builder.Build();
        configureApp?.Invoke(app);
        await app.StartAsync();
        return new TestService(app, exported);
    }

    public Dictionary<string, object> ResourceAttributes() =>
        Services
            .GetRequiredService<TracerProvider>()
            .GetResource()
            .Attributes.ToDictionary(attribute => attribute.Key, attribute => attribute.Value);

    public void Flush()
    {
        Services.GetRequiredService<TracerProvider>().ForceFlush();
        Services.GetRequiredService<MeterProvider>().ForceFlush();
        Services.GetRequiredService<LoggerProvider>().ForceFlush();
    }

    public List<MetricPoint> MetricPoints(string name)
    {
        var points = new List<MetricPoint>();
        foreach (Metric metric in Metrics.Where(metric => metric.Name == name))
        {
            foreach (ref readonly MetricPoint point in metric.GetMetricPoints())
            {
                points.Add(point);
            }
        }
        return points;
    }

    public async ValueTask DisposeAsync()
    {
        await _app.StopAsync();
        await _app.DisposeAsync();
    }

    private sealed class Exported
    {
        public ExportedItems<Activity> Spans { get; } = new();

        public ExportedItems<Metric> Metrics { get; } = new();

        public ExportedItems<LogRecord> Logs { get; } = new();
    }
}
