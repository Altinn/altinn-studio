using System.Threading;
using System.Threading.Tasks;
using Altinn.Studio.Designer.ModelBinding.Constants;
using Altinn.Studio.Designer.Models.Platform;
using Altinn.Studio.Designer.Scheduling;
using Altinn.Studio.Designer.Services.Interfaces;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Altinn.Studio.Designer.Controllers.Platform;

/// <summary>
/// The published apps of every service owner, for the platform-wide admin pages of the Studio team.
/// </summary>
[ApiController]
[Authorize(Policy = AltinnPolicy.MustHaveStudioPlatformAccess)]
[Route("designer/api/v1/platform/published-apps")]
public sealed class PlatformPublishedAppsController(IPlatformPublishedAppsService platformPublishedAppsService)
    : ControllerBase
{
    private const int DefaultPeriodMonths = 6;
    private const int MaxPeriodMonths = 24;

    /// <summary>
    /// Gets the number of published apps per service owner in an environment, and the daily totals of the last
    /// <paramref name="months"/> months.
    /// </summary>
    [HttpGet]
    public async Task<ActionResult<PlatformPublishedApps>> GetPublishedApps(
        [FromQuery] string environment,
        [FromQuery] int months = DefaultPeriodMonths,
        CancellationToken cancellationToken = default
    )
    {
        if (environment is null || !PublishedAppsCountJobConstants.IsCountedEnvironment(environment))
        {
            return BadRequest(
                $"environment must be one of: {string.Join(", ", PublishedAppsCountJobConstants.Environments)}."
            );
        }

        if (months is < 1 or > MaxPeriodMonths)
        {
            return BadRequest($"months must be between 1 and {MaxPeriodMonths}.");
        }

        return await platformPublishedAppsService.GetPublishedApps(
            environment.ToLowerInvariant(),
            months,
            cancellationToken
        );
    }
}
