using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using OpenTelemetry;
using OpenTelemetry.Logs;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;

namespace Altinn.Studio.Common.Telemetry;

/// <summary>
/// The OpenTelemetry setup every Studio service and the App backend share, as the observability standard decides.
/// </summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
static class AltinnStudioOpenTelemetry
{
    private const string LocalServiceVersion = "dev";
    private const string OtlpEndpointVariable = "OTEL_EXPORTER_OTLP_ENDPOINT";

    // .NET's own instrumentation of ASP.NET Core and HttpClient, which the SDK collects without an instrumentation
    // library. The sources and meters are those the OpenTelemetry instrumentation libraries listen to. A source or
    // meter that a service doesn't use costs nothing.
    private static readonly string[] _frameworkSources =
    [
        "Microsoft.AspNetCore",
        "Microsoft.AspNetCore.SignalR.Server",
        "Microsoft.AspNetCore.Components",
        "Microsoft.AspNetCore.Components.Server.Circuits",
        "System.Net.Http",
    ];

    private static readonly string[] _frameworkMeters =
    [
        "Microsoft.AspNetCore.Hosting",
        "Microsoft.AspNetCore.Server.Kestrel",
        "Microsoft.AspNetCore.Http.Connections",
        "Microsoft.AspNetCore.Routing",
        "Microsoft.AspNetCore.Diagnostics",
        "Microsoft.AspNetCore.RateLimiting",
        "Microsoft.AspNetCore.Components",
        "Microsoft.AspNetCore.Components.Server.Circuits",
        "Microsoft.AspNetCore.Components.Lifecycle",
        "Microsoft.AspNetCore.Authorization",
        "Microsoft.AspNetCore.Authentication",
        "Microsoft.AspNetCore.Identity",
        "Microsoft.AspNetCore.MemoryPool",
        "System.Net.Http",
        "System.Net.NameResolution",
        "System.Runtime",
    ];

    extension(IServiceCollection services)
    {
        /// <summary>
        /// Registers OpenTelemetry with everything every Studio service shares, and returns the builder for what is
        /// specific to the service, such as an instrumentation library or a processor.
        /// </summary>
        /// <remarks>
        /// <para>
        /// The resource has <c>service.name</c>, <c>service.version</c> and <c>service.instance.id</c>.
        /// <c>OTEL_SERVICE_NAME</c> and <c>OTEL_RESOURCE_ATTRIBUTES</c> take precedence over the code's defaults, except
        /// for <c>service.version</c> and the other attributes the build knows for certain.
        /// </para>
        /// <para>
        /// Requests, HttpClient calls and the runtime are traced and measured by .NET itself, without OpenTelemetry's
        /// instrumentation libraries. A middleware that runs before every other leaves probes, the requests under
        /// <c>/health</c>, out of traces and the request metrics, leaves out of traces the requests the service
        /// excludes, redacts every value in a request's <c>url.query</c>, and lets the service enrich a request's span
        /// when the request has been handled. HttpClient replaces the query in <c>url.full</c> with <c>*</c> itself.
        /// </para>
        /// <para>
        /// Every span is recorded, whatever the caller decided or <c>OTEL_TRACES_SAMPLER</c> says, since the collectors
        /// sample. A sampler the service sets replaces this one, so a service doesn't set one.
        /// </para>
        /// <para>
        /// The OTLP exporters are added only when the deployment sets <c>OTEL_EXPORTER_OTLP_ENDPOINT</c>. A service without
        /// a collector then sends nothing and logs no export errors, rather than falling back to the SDK's default
        /// endpoint. The per-signal endpoint variables don't turn exporting on. The exporters read the endpoint, the
        /// protocol and the other <c>OTEL_*</c> settings themselves, and the deployment sets the export interval with
        /// <c>OTEL_METRIC_EXPORT_INTERVAL</c>. Each signal's exporter is added on its own, so that the service, or an
        /// app, can add more OTLP exporters, each with its own name, such as
        /// <c>AddOtlpExporter("my-backend", options =&gt; …)</c>.
        /// </para>
        /// <para>
        /// A processor runs before the exporters only when it comes in
        /// <see cref="AltinnStudioOpenTelemetryOptions.SpanProcessors"/> or
        /// <see cref="AltinnStudioOpenTelemetryOptions.LogProcessors"/>. One the service adds to the returned builder
        /// runs after the exporter has the span or log record, so it must not change it.
        /// </para>
        /// <para>
        /// Exceptions aren't recorded as span events. Set <c>error.type</c> on the span and log the exception once, at
        /// Error where a unit of work fails.
        /// </para>
        /// <para>
        /// Log scopes are off, since they can carry request paths. A service that wants them sets <c>IncludeScopes</c>
        /// with <c>services.Configure&lt;OpenTelemetryLoggerOptions&gt;</c>.
        /// </para>
        /// </remarks>
        /// <param name="configuration">The host's configuration, from which the OTLP endpoint variable is read.</param>
        /// <param name="options">What the service tells the setup about itself.</param>
        public OpenTelemetryBuilder AddAltinnStudioOpenTelemetry(
            IConfiguration configuration,
            AltinnStudioOpenTelemetryOptions options
        )
        {
            ArgumentNullException.ThrowIfNull(configuration);
            ArgumentNullException.ThrowIfNull(options);
            ArgumentException.ThrowIfNullOrWhiteSpace(options.InstrumentationName);
            bool export = options.Export && !string.IsNullOrWhiteSpace(configuration[OtlpEndpointVariable]);
            Workload.EnsureStartTime(options.InstrumentationName, options.InstrumentationVersion);

            // First, so that its middleware runs before any other startup filter's, such as one that answers probes.
            services.Insert(0, ServiceDescriptor.Singleton<IStartupFilter>(new RequestTelemetry(options)));

            if (options.LogExport == LogExport.WarningAndAbove)
            {
                // The pipeline drops log records below WARN, so they aren't exported. Other log providers still get them.
                services.AddLogging(logging =>
                    logging.AddFilter<OpenTelemetryLoggerProvider>(category: null, LogLevel.Warning)
                );
            }

            OpenTelemetryBuilder builder = services
                .AddOpenTelemetry()
                .ConfigureResource(resource => ConfigureResource(resource, options))
                .WithTracing(tracing =>
                    tracing
                        // Every span is recorded, also when the caller decided not to sample, except under a local
                        // span that isn't recorded, such as a probe left out of traces: its children would otherwise
                        // be exported without their parent.
                        .SetSampler(
                            new ParentBasedSampler(
                                rootSampler: new AlwaysOnSampler(),
                                remoteParentSampled: new AlwaysOnSampler(),
                                remoteParentNotSampled: new AlwaysOnSampler(),
                                localParentSampled: new AlwaysOnSampler(),
                                localParentNotSampled: new AlwaysOffSampler()
                            )
                        )
                        .AddSource([options.InstrumentationName, .. options.AdditionalSources, .. _frameworkSources])
                )
                .WithMetrics(metrics =>
                    metrics.AddMeter([options.InstrumentationName, .. options.AdditionalMeters, .. _frameworkMeters])
                )
                .WithLogging(configureBuilder: null, logging => logging.IncludeFormattedMessage = true);

            // The processors before the exporters, which run in the order they're added. The cross-cutting
            // UseOtlpExporter would put its exporters last by itself, but the SDK then refuses every other OTLP exporter.
            builder
                .WithTracing(tracing =>
                {
                    foreach (BaseProcessor<Activity> processor in options.SpanProcessors)
                    {
                        tracing.AddProcessor(processor);
                    }
                    if (export)
                    {
                        tracing.AddOtlpExporter();
                    }
                })
                .WithLogging(logging =>
                {
                    foreach (BaseProcessor<LogRecord> processor in options.LogProcessors)
                    {
                        logging.AddProcessor(processor);
                    }
                    if (export)
                    {
                        logging.AddOtlpExporter();
                    }
                });

            if (export)
            {
                builder.WithMetrics(metrics => metrics.AddOtlpExporter());
            }

            return builder;
        }
    }

    /// <summary>
    /// The <c>service.version</c> of a service: its assembly's informational version, or <c>dev</c> when it has none.
    /// </summary>
    /// <remarks>
    /// The .NET SDK gives every assembly an informational version, by default <c>1.0.0</c> with the commit appended.
    /// A service's project therefore sets <c>&lt;InformationalVersion&gt;dev&lt;/InformationalVersion&gt;</c> and
    /// <c>&lt;IncludeSourceRevisionInInformationalVersion&gt;false&lt;/IncludeSourceRevisionInInformationalVersion&gt;</c>,
    /// so that a local build reports <c>dev</c> and an image build exactly the version it passes.
    /// </remarks>
    public static string ServiceVersionOf(Assembly serviceAssembly)
    {
        ArgumentNullException.ThrowIfNull(serviceAssembly);
        string? version = serviceAssembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()
            ?.InformationalVersion;
        return string.IsNullOrWhiteSpace(version) ? LocalServiceVersion : version;
    }

    private static void ConfigureResource(ResourceBuilder resource, AltinnStudioOpenTelemetryOptions options)
    {
        if (options.DefaultServiceName is not null)
        {
            resource.AddService(options.DefaultServiceName, autoGenerateServiceInstanceId: false);
        }

        Dictionary<string, object> buildAttributes = options.BuildResourceAttributes.ToDictionary(
            StringComparer.Ordinal
        );
        if (options.ServiceAssembly is not null)
        {
            buildAttributes["service.version"] = ServiceVersionOf(options.ServiceAssembly);
        }

        resource
            .AddAttributes([
                new KeyValuePair<string, object>("service.instance.id", Workload.InstanceId),
                .. options.DefaultResourceAttributes,
            ])
            // Detected again after the defaults above, so that the deployment's OTEL_SERVICE_NAME and
            // OTEL_RESOURCE_ATTRIBUTES take precedence over them.
            .AddEnvironmentVariableDetector()
            .AddAttributes(buildAttributes);
    }
}
