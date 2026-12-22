using System.Net;
using Altinn.App.Core.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Altinn.App.Clients.Fiks.FiksArkiv;

internal static class WorkflowEngineReadinessDI
{
    internal static void AddWorkflowEngineReadiness(this IServiceCollection services)
    {
        services
            .AddHttpClient(nameof(WorkflowEngineReadiness), client => client.Timeout = TimeSpan.FromSeconds(5))
            .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false });
        services.AddSingleton<WorkflowEngineReadiness>();
    }
}

internal sealed class WorkflowEngineReadiness(
    IHttpClientFactory clients,
    IOptionsMonitor<PlatformSettings> settings,
    ILogger<WorkflowEngineReadiness> logger
)
{
    public async Task<string?> GetUnavailableReason(CancellationToken cancellationToken)
    {
        try
        {
            using var client = clients.CreateClient(nameof(WorkflowEngineReadiness));
            var endpoint = settings.CurrentValue.ApiWorkflowEngineEndpoint.TrimEnd('/');
            using var response = await client.GetAsync($"{endpoint}/health/ready", cancellationToken);
            // Only an unhealthy engine (503) or a gateway failure (502/504) should stop delivery.
            // The readiness route can be missing or broken while the mailbox still works.
            if (
                response.StatusCode
                is HttpStatusCode.BadGateway
                    or HttpStatusCode.ServiceUnavailable
                    or HttpStatusCode.GatewayTimeout
            )
                return $"workflow engine not ready (HTTP {(int)response.StatusCode})";

            if (response.StatusCode != HttpStatusCode.OK)
                logger.LogDebug(
                    "Workflow engine readiness returned {http.response.status_code}. Assuming ready.",
                    (int)response.StatusCode
                );
            return null;
        }
        catch (Exception e) when (e is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            return $"workflow engine unreachable ({e.GetType().Name})";
        }
    }
}
