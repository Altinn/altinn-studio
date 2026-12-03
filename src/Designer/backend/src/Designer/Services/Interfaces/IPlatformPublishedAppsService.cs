using System.Threading;
using System.Threading.Tasks;
using Altinn.Studio.Designer.Models.Platform;

namespace Altinn.Studio.Designer.Services.Interfaces;

public interface IPlatformPublishedAppsService
{
    /// <summary>
    /// Gets the published apps per service owner in an environment and the daily totals of the last
    /// <paramref name="months"/> months.
    /// </summary>
    Task<PlatformPublishedApps> GetPublishedAppsAsync(
        string environment,
        int months,
        CancellationToken cancellationToken = default
    );
}
