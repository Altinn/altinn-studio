using System.Collections.Generic;
using System.Reflection;

namespace Altinn.Studio.Common.Telemetry;

/// <summary>
/// What a service tells the shared OpenTelemetry setup about itself. Everything else is the same in every service.
/// </summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed class AltinnStudioOpenTelemetryOptions
{
    /// <summary>
    /// The name of the service's own <see cref="System.Diagnostics.ActivitySource"/> and
    /// <see cref="System.Diagnostics.Metrics.Meter"/>. The setup collects their spans and metrics, and reports
    /// <c>altinn.workload.start_time</c> on a meter of this name.
    /// </summary>
    public required string InstrumentationName { get; init; }

    /// <summary>
    /// The service's own assembly, whose informational version is the <c>service.version</c>, which the deployment
    /// can't override. An image build sets it with <c>/p:InformationalVersion=…</c>. Null leaves
    /// <c>service.version</c> to <c>OTEL_RESOURCE_ATTRIBUTES</c>, for a process whose version only the deployment
    /// knows, such as an app's.
    /// </summary>
    public Assembly? ServiceAssembly { get; init; }

    /// <summary>
    /// The <c>service.name</c> when the deployment sets no <c>OTEL_SERVICE_NAME</c>.
    /// </summary>
    public string? DefaultServiceName { get; init; }

    /// <summary>
    /// Other sources the service's spans come from, such as a library's.
    /// </summary>
    public IReadOnlyList<string> AdditionalSources { get; init; } = [];

    /// <summary>
    /// Other meters the service's metrics come from, such as a library's.
    /// </summary>
    public IReadOnlyList<string> AdditionalMeters { get; init; } = [];

    /// <summary>
    /// Resource attributes that the deployment's <c>OTEL_RESOURCE_ATTRIBUTES</c> can override.
    /// </summary>
    public IReadOnlyDictionary<string, object> DefaultResourceAttributes { get; init; } =
        new Dictionary<string, object>();

    /// <summary>
    /// Resource attributes that only the build knows for certain, such as a library's version. They take precedence
    /// over the deployment's, as <c>service.version</c> from <see cref="ServiceAssembly"/> does.
    /// </summary>
    public IReadOnlyDictionary<string, object> BuildResourceAttributes { get; init; } =
        new Dictionary<string, object>();

    /// <summary>
    /// Whether the service may export. It exports only when this is true and the deployment sets
    /// <c>OTEL_EXPORTER_OTLP_ENDPOINT</c>. False keeps a process, such as a test host, from exporting whatever the
    /// configuration says.
    /// </summary>
    public bool Export { get; init; } = true;

    /// <summary>
    /// Which log records the service exports.
    /// </summary>
    public LogExport LogExport { get; init; } = LogExport.WarningAndAbove;
}

/// <summary>
/// Which log records a service exports. Other log providers, such as the console, get every record their own
/// configuration lets through.
/// </summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
enum LogExport
{
    /// <summary>
    /// WARN and above, whatever the logging configuration says, as the observability standard asks of a service.
    /// </summary>
    WarningAndAbove,

    /// <summary>
    /// What the service's logging configuration lets through, for a process whose owner decides, such as an app.
    /// </summary>
    AsConfigured,
}
