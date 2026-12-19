using System.Data;
using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using Altinn.Studio.Common.Telemetry;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using OpenTelemetry.Exporter;
using OpenTelemetry.Metrics;
using OpenTelemetry.Trace;

namespace WorkflowEngine.Telemetry.Extensions;

/// <summary>
/// Service collection extensions for registering the engine's OpenTelemetry pipeline.
/// </summary>
public static class ServiceCollectionExtensions
{
    /// <summary>
    /// Room for every series of <see cref="Metrics.WorkflowCount"/>: up to 1,001 namespaces with 9 statuses each. The
    /// SDK's default of 2,000 series would fold the rest into one.
    /// </summary>
    private const int WorkflowCountCardinalityLimit = 10_000;

    extension(IServiceCollection services)
    {
        /// <summary>
        /// Registers the engine's OpenTelemetry pipeline (tracing, metrics, logs), and the OTLP exporter when the
        /// deployment sets the OTLP endpoint.
        /// </summary>
        /// <remarks>
        /// The shared setup exports traces, metrics and logs exactly when <c>OTEL_EXPORTER_OTLP_ENDPOINT</c> is set, as
        /// <see cref="AltinnStudioOpenTelemetry"/> describes. The instrumentation, sources and meters are registered
        /// either way.
        /// </remarks>
        /// <param name="configuration">The host's configuration, from which the OTLP endpoint variable is read.</param>
        /// <param name="emitQueryParameters">Include EF Core SQL parameter values on database spans. Disable in production to avoid PII leakage.</param>
        /// <param name="enableDatabaseInstrumentation">Enable EF Core and Npgsql tracing instrumentation. Implies <paramref name="enableDatabaseMetrics"/>.</param>
        /// <param name="enableDatabaseMetrics">Enable Npgsql connection pool and command metrics.</param>
        /// <param name="traceSamplingRate">Trace sampling rate between 0.0 (drop all) and 1.0 (keep all). Metrics and logs are always exported at full fidelity.</param>
        public IServiceCollection AddTelemetry(
            IConfiguration configuration,
            bool emitQueryParameters = false,
            bool enableDatabaseInstrumentation = false,
            bool enableDatabaseMetrics = true,
            double traceSamplingRate = 1.0
        )
        {
            // The log exporter falls back to these batch settings too, where OTEL_BLRP_* sets none.
            services.Configure<OtlpExporterOptions>(opts =>
            {
                opts.BatchExportProcessorOptions.MaxQueueSize = 2048;
                opts.BatchExportProcessorOptions.MaxExportBatchSize = 512;
                opts.BatchExportProcessorOptions.ScheduledDelayMilliseconds = 2000;
                opts.BatchExportProcessorOptions.ExporterTimeoutMilliseconds = 5000;
            });

            services
                .AddAltinnStudioOpenTelemetry(
                    configuration,
                    new AltinnStudioOpenTelemetryOptions
                    {
                        InstrumentationName = Metrics.ServiceName,
                        ServiceAssembly = Metrics.ServiceAssembly,
                        DefaultServiceName = Metrics.ServiceName,
                        ExcludeRequestFromTraces = IsHealthCheckOrDashboard,
                    }
                )
                .WithTracing(builder =>
                {
                    if (traceSamplingRate < 1.0)
                    {
                        builder.SetSampler(
                            new ParentBasedSampler(
                                new TraceIdRatioBasedSampler(Math.Clamp(traceSamplingRate, 0.0, 1.0))
                            )
                        );
                    }

                    if (enableDatabaseInstrumentation)
                    {
                        builder.AddSource("Npgsql");
                        builder.AddEntityFrameworkCoreInstrumentation(opts =>
                        {
                            opts.EnrichWithIDbCommand = (activity, command) =>
                            {
                                var commandType = command.CommandText switch
                                {
                                    var t when t.StartsWith("SELECT", StringComparison.OrdinalIgnoreCase) => "Select",
                                    var t when t.StartsWith("INSERT", StringComparison.OrdinalIgnoreCase) => "Insert",
                                    var t when t.StartsWith("UPDATE", StringComparison.OrdinalIgnoreCase) => "Update",
                                    var t when t.StartsWith("DELETE", StringComparison.OrdinalIgnoreCase) => "Delete",
                                    var t when t.StartsWith("CREATE", StringComparison.OrdinalIgnoreCase) => "Create",
                                    var t when t.StartsWith("ALTER", StringComparison.OrdinalIgnoreCase) => "Alter",
                                    var t when t.StartsWith("DROP", StringComparison.OrdinalIgnoreCase) => "Drop",
                                    var t when t.StartsWith("LOCK", StringComparison.OrdinalIgnoreCase) => "Lock",
                                    _ => "Unknown",
                                };

                                activity.DisplayName = $"SQL EFCore: {commandType} @ {command.Connection?.Database}";

                                if (emitQueryParameters)
                                {
                                    SetQueryParameterTags(activity, command.Parameters);
                                }
                            };
                        });
                    }
                })
                .WithMetrics(builder =>
                {
                    // Bucket boundaries (in seconds) for workflow/step/mainloop timing histograms.
                    // Spans sub-millisecond (per-step DB write overhead) up to multi-minute workflows.
                    // Without sub-ms boundaries, histogram_quantile linearly interpolates inside the
                    // lowest bucket and pins to a constant value — e.g. P95 = 0.95 × 5ms = 4.75ms when
                    // all samples land in (0, 5ms].
                    double[] durationBuckets =
                    [
                        0.0001,
                        0.0005,
                        0.001,
                        0.0025,
                        0.005,
                        0.01,
                        0.025,
                        0.05,
                        0.1,
                        0.25,
                        0.5,
                        1,
                        2.5,
                        5,
                        10,
                        30,
                        60,
                        120,
                        300,
                    ];
                    var durationView = new ExplicitBucketHistogramConfiguration { Boundaries = durationBuckets };

                    // Bucket boundaries (in seconds) for mailbox receiver wake latency. A release is
                    // bounded by the processor's 500ms idle poll, so the healthy population is entirely
                    // below where `durationBuckets` gets interesting — it needs resolution around the
                    // poll ceiling, not around 5 minutes.
                    // The tail past 1s is worker starvation rather than wake latency, so it is coarse.
                    double[] wakeLatencyBuckets =
                    [
                        0.0005,
                        0.001,
                        0.0025,
                        0.005,
                        0.01,
                        0.02,
                        0.05,
                        0.1,
                        0.2,
                        0.5,
                        1,
                        2,
                        5,
                        10,
                        30,
                        60,
                    ];
                    var wakeLatencyView = new ExplicitBucketHistogramConfiguration { Boundaries = wakeLatencyBuckets };

                    // Bucket boundaries (in seconds) for consumed step wait budget. The population runs
                    // from `MinStepDeferDelay` (1s) to `MaxStepWaitBudget` (14d), so every boundary in
                    // `durationBuckets` above 1s would sit inside a single decade of it and everything
                    // else would land in the +Inf overflow, where `histogram_quantile` cannot report at
                    // all. Boundaries at 86400 and 1209600 are the two configured budgets themselves —
                    // `DefaultStepWaitBudget` and the `MaxStepWaitBudget` cap — so "approaching budget"
                    // is a bucket an operator can read directly, and nothing overflows.
                    double[] waitBudgetBuckets =
                    [
                        1,
                        2,
                        5,
                        10,
                        30,
                        60,
                        300,
                        900,
                        1800,
                        3600,
                        10800,
                        21600,
                        43200,
                        86400,
                        259200,
                        604800,
                        1209600,
                    ];
                    var waitBudgetView = new ExplicitBucketHistogramConfiguration { Boundaries = waitBudgetBuckets };

                    if (enableDatabaseInstrumentation)
                    {
                        builder.AddMeter("Microsoft.EntityFrameworkCore");
                    }

                    if (enableDatabaseMetrics)
                    {
                        builder.AddMeter("Npgsql");
                    }

                    // Views match by instrument name, so they take it from the instrument: a stale name would
                    // silently leave the instrument on the SDK's default buckets.
                    builder
                        .AddView(Metrics.WorkflowQueueTime.Name, durationView)
                        .AddView(Metrics.WorkflowServiceTime.Name, durationView)
                        .AddView(Metrics.WorkflowTotalTime.Name, durationView)
                        .AddView(Metrics.StepQueueTime.Name, durationView)
                        .AddView(Metrics.StepServiceTime.Name, durationView)
                        .AddView(Metrics.StepTotalTime.Name, durationView)
                        .AddView(Metrics.EngineMainLoopQueueTime.Name, durationView)
                        .AddView(Metrics.EngineMainLoopServiceTime.Name, durationView)
                        .AddView(Metrics.EngineMainLoopTotalTime.Name, durationView)
                        .AddView(Metrics.CollectionEventReadDuration.Name, durationView)
                        .AddView(Metrics.MailboxReceiverWakeLatency.Name, wakeLatencyView)
                        .AddView(Metrics.StepWaitDuration.Name, waitBudgetView)
                        .AddView(
                            Metrics.WorkflowCount.Name,
                            new MetricStreamConfiguration { CardinalityLimit = WorkflowCountCardinalityLimit }
                        );
                });

            return services;
        }
    }

    /// <summary>
    /// Whether a request is a health check, such as <c>/api/v1/health/ready</c>, or comes from the dashboard. Neither is
    /// the engine's work, so both stay out of traces.
    /// </summary>
    internal static bool IsHealthCheckOrDashboard(HttpRequest request)
    {
        var path = request.Path.Value ?? "";
        return path.Contains("/health", StringComparison.OrdinalIgnoreCase)
            || path.Contains("/dashboard", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Sets one <c>db.query.parameter.&lt;name&gt;</c> attribute per parameter, as the semantic conventions name
    /// them: keyed by the parameter's name without its <c>@</c> placeholder prefix, or by its 0-based index when
    /// it has none, with a string representation of the value. A null value sets nothing.
    /// </summary>
    private static void SetQueryParameterTags(Activity activity, IDataParameterCollection parameters)
    {
        int index = 0;
        foreach (IDataParameter parameter in parameters)
        {
            var name = parameter.ParameterName.TrimStart('@');
            var key =
                TelemetryAttributes.DbQueryParameterPrefix
                + (name.Length > 0 ? name : index.ToString(CultureInfo.InvariantCulture));

            activity.SetTag(key, FormatQueryParameterValue(parameter.Value));
            index++;
        }
    }

    private static string? FormatQueryParameterValue(object? value) =>
        value switch
        {
            null or DBNull => null,
            string text => text,
            IFormattable formattable => formattable.ToString(null, CultureInfo.InvariantCulture),
            _ => JsonSerializer.Serialize(value),
        };
}
