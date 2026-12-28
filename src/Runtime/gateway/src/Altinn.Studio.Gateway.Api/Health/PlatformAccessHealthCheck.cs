using Altinn.Studio.Gateway.Api.Settings;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Options;
using OpenTelemetry;

namespace Altinn.Studio.Gateway.Api.Health;

/// <summary>
/// Checks that apps can reach the Altinn Platform through the platform proxy. It calls the proxy's health port, which
/// answers whether a ready proxy pod can sign tokens, identify apps and get an answer from the platform. The health
/// port forwards nothing, so the gateway never gets requests signed as the service owner. Without ready proxy pods,
/// the Service has no endpoints, and Linkerd fails the request.
/// </summary>
internal sealed class PlatformAccessHealthCheck(
    IHttpClientFactory httpClientFactory,
    IOptions<RuntimeHealthSettings> settings
) : IHealthCheck
{
    public const string Name = "platform-access";
    public const string HttpClientName = "platform-access-health";

    public async Task<HealthCheckResult> CheckHealthAsync(
        HealthCheckContext context,
        CancellationToken cancellationToken = default
    )
    {
        // A check isn't traffic, and the gateway keeps every trace it starts.
        using var _ = SuppressInstrumentationScope.Begin();

        var client = httpClientFactory.CreateClient(HttpClientName);
        using var response = await client.GetAsync(settings.Value.PlatformProxyHealthUrl, cancellationToken);

        return response.IsSuccessStatusCode
            ? HealthCheckResult.Healthy()
            : HealthCheckResult.Unhealthy($"The platform proxy answered {(int)response.StatusCode}.");
    }
}
