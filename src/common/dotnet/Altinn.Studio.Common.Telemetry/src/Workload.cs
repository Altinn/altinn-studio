using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Diagnostics.Metrics;

namespace Altinn.Studio.Common.Telemetry;

/// <summary>
/// How a process identifies itself and reports when it started, the same in every Studio service, as the
/// observability standard decides. Together they give a dashboard the processes reporting, a mark for each restart or
/// scale-up, and, as the earliest start per <c>service.version</c>, a mark for each deploy.
/// </summary>
internal static class Workload
{
    /// <summary>
    /// The one metric every service reports under the same name, outside its own <c>altinn.&lt;service&gt;.</c>
    /// namespace.
    /// </summary>
    public const string StartTimeMetricName = "altinn.workload.start_time";

    private static readonly double _startTime = ResolveProcessStartTime();

    // One gauge per meter name and process, so that every meter provider in the process, as with several test hosts,
    // sees one start time on each meter.
    private static readonly ConcurrentDictionary<string, ObservableGauge<double>> _startTimeGauges = new(
        StringComparer.Ordinal
    );

    /// <summary>
    /// The <c>service.instance.id</c> resource attribute when the deployment sets none in <c>OTEL_RESOURCE_ATTRIBUTES</c>:
    /// a UUID generated once per process, so a restart gets a new one even inside the same pod. Every trace, metric and
    /// log the process exports carries the same value. It identifies a process, not an Altinn instance.
    /// </summary>
    public static string InstanceId { get; } = Guid.NewGuid().ToString();

    /// <summary>
    /// Makes sure the <c>altinn.workload.start_time</c> gauge exists on a meter of the given name and version: the process start
    /// time in seconds since the Unix epoch, reported at every collection whether or not the service is doing
    /// anything. It's on the service's own meter, since the collectors of some clusters, such as an app's, keep
    /// metrics only from the service's meter.
    /// </summary>
    /// <param name="meterName">The name of the service's meter.</param>
    /// <param name="meterVersion">The version of the service's meter, if it has one.</param>
    public static void EnsureStartTime(string meterName, string? meterVersion = null) =>
        _startTimeGauges.GetOrAdd(
            $"{meterName}@{meterVersion}",
            static (_, meter) =>
                new Meter(meter.Name, meter.Version).CreateObservableGauge(
                    StartTimeMetricName,
                    static () => _startTime,
                    unit: "s",
                    description: "Process start time in seconds since the Unix epoch."
                ),
            (Name: meterName, Version: meterVersion)
        );

    private static double ResolveProcessStartTime()
    {
        using var process = Process.GetCurrentProcess();
        return new DateTimeOffset(process.StartTime.ToUniversalTime()).ToUnixTimeMilliseconds() / 1000d;
    }
}
