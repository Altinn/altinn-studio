using System.Collections.Generic;
using System.Linq;
using Altinn.Platform.Storage.Interface.Enums;

namespace Altinn.Studio.Designer.Helpers;

public static class AppStatusExtensions
{
    /// <summary>
    /// The statuses a released version of the app can carry. <see cref="AppStatus.Withdrawn"/> is only set when the
    /// app is undeployed.
    /// </summary>
    public static readonly IReadOnlyList<AppStatus> ReleaseStatuses =
    [
        AppStatus.UnderDevelopment,
        AppStatus.Completed,
        AppStatus.Deprecated,
    ];

    /// <summary>Whether a released version of the app can carry the status.</summary>
    public static bool IsReleaseStatus(this AppStatus status) => ReleaseStatuses.Contains(status);
}
