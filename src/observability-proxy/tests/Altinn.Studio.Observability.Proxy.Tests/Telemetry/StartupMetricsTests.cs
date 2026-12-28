using System.Globalization;

namespace Altinn.Studio.Observability.Proxy.Tests.Telemetry;

/// <summary>
/// The metrics of requests the proxy sends while it starts. These depend on timing, so they run on
/// their own rather than beside the rest of the suite, whose load would stretch the timings.
/// </summary>
[Collection(nameof(StartupMetricsTests))]
[CollectionDefinition(nameof(StartupMetricsTests), DisableParallelization = true)]
public sealed class StartupMetricsTests
{
    [Fact]
    public async Task HealthProbesUnderWayAtStartup_LeaveNoActiveRequestsBehind()
    {
        // The reverse proxy sends its first health probes as its routes are mapped, before the host
        // starts. Unless metrics are collected from before then, those probes go uncounted, and on
        // .NET 11 the host can fail to start. On .NET 10, a probe that finished around host start
        // could also be counted as finished but not as started, which left the backend's
        // http.client.active_requests below zero for good. Each of these happens on some starts and
        // not others, so several proxies start at once, each with probes that take two seconds.
        var results = await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => StartWithSlowProbesAsync()));

        Assert.All(
            results,
            result =>
            {
                Assert.True(result.Probes >= 3, $"{result.Probes} probes counted");
                Assert.Equal(0, result.ActiveRequests);
            }
        );
    }

    private static async Task<(double Probes, double ActiveRequests)> StartWithSlowProbesAsync()
    {
        await using var slowHealth = await TestWebApplication.StartDownstreamAsync(async context =>
        {
            if (context.Request.Path == "/health")
            {
                await Task.Delay(TimeSpan.FromSeconds(2), context.RequestAborted);
            }
        });
        var configuration = ProxyConfiguration.WithBothTokens(slowHealth.Address);
        // A later round must never make up for an uncounted startup probe.
        configuration["ObservabilityProxy:Downstreams:Storage:HealthCheckIntervalSeconds"] = "3600";
        await using var proxy = await TestWebApplication.StartProxyAsync(configuration);
        var backend = ("server_port", new Uri(slowHealth.Address).Port.ToString(CultureInfo.InvariantCulture));

        // The exporter observes active requests before it snapshots durations. A probe finishing
        // in between can appear in both. Allow a fresh scrape, but still fail on a negative count.
        var metrics = await proxy.ScrapeUntilAsync(scraped =>
            scraped.Sum("http_client_request_duration_seconds_count", backend) >= 3
            && scraped.Sum("http_client_active_requests", backend) <= 0
        );
        return (
            metrics.Sum("http_client_request_duration_seconds_count", backend),
            metrics.Sum("http_client_active_requests", backend)
        );
    }
}
