namespace Altinn.Studio.Gateway.Api.Settings;

internal sealed class MetricsClientSettings
{
    internal enum MetricsClientProvider
    {
        AzureMonitor,
    }

    public required MetricsClientProvider Provider { get; set; }

    /// <summary>
    /// Whether the apps send telemetry to the products Application Insights resource, <c>{org}-{env}-products-ai</c>
    /// in <c>{org}-{env}-monitor-rg</c>, instead of <c>{org}-{env}-ai</c> in <c>monitor-{org}-{env}-rg</c>.
    /// </summary>
    public bool ProductsApplicationInsights { get; set; }
}
