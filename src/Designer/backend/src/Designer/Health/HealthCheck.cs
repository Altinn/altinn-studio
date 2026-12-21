using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace Altinn.Studio.Designer.Health;

/// <summary>
/// Health check service configured in startup https://docs.microsoft.com/en-us/aspnet/core/host-and-deploy/health-checks
/// Listen to
/// </summary>
public class HealthCheck : IHealthCheck
{
    /// <summary>
    /// The tag of the checks that <c>/health/ready</c> runs: whether Designer can serve, including any dependency it
    /// can't serve without.
    /// </summary>
    public const string ReadyTag = "ready";

    /// <inheritdoc/>
    public Task<HealthCheckResult> CheckHealthAsync(
        HealthCheckContext context,
        CancellationToken cancellationToken = default
    )
    {
        return Task.FromResult(HealthCheckResult.Healthy("A healthy result."));
    }
}
