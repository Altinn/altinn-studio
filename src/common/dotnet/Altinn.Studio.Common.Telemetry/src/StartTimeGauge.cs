using System;
using System.Diagnostics;
using System.Diagnostics.Metrics;

namespace Altinn.Studio.Common.Telemetry;

/// <summary>
/// The <c>altinn.workload.start_time</c> gauge, on the meter the caller gives it. Internal, so that the app libraries
/// compile it in without a package dependency or a public type.
/// </summary>
internal static class StartTimeGauge
{
    /// <summary>
    /// The one metric every Studio process reports under the same name, outside its own namespace.
    /// </summary>
    public const string MetricName = "altinn.workload.start_time";

    private static readonly double _startTime = ResolveProcessStartTime();

    /// <summary>
    /// Creates the gauge on <paramref name="meter"/>: the process start time in seconds since the Unix epoch, reported
    /// at every collection whether or not the process is doing anything. Create it once per process, so that every
    /// meter provider in the process sees one gauge, as with several test hosts.
    /// </summary>
    /// <param name="meter">The meter to report it on.</param>
    /// <returns>The gauge.</returns>
    public static ObservableGauge<double> Create(Meter meter) =>
        meter.CreateObservableGauge(
            MetricName,
            static () => _startTime,
            unit: "s",
            description: "Process start time in seconds since the Unix epoch."
        );

    private static double ResolveProcessStartTime()
    {
        using var process = Process.GetCurrentProcess();
        return new DateTimeOffset(process.StartTime.ToUniversalTime()).ToUnixTimeMilliseconds() / 1000d;
    }
}
