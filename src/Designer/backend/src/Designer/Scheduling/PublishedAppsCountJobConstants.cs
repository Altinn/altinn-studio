using System;
using System.Collections.Generic;
using System.Linq;
using Quartz;

namespace Altinn.Studio.Designer.Scheduling;

public static class PublishedAppsCountJobConstants
{
    public const string JobName = nameof(PublishedAppsCountJob);
    public const string TriggerName = $"{JobName}Trigger";
    public const string CronScheduleNightly = "0 0 4 * * ?";

    public static readonly JobKey JobKey = new(JobName);
    public static readonly TimeSpan JobTimeout = TimeSpan.FromHours(1);

    /// <summary>
    /// The environments the platform view shows. The other test environments hold only test apps.
    /// </summary>
    public static readonly IReadOnlyList<string> Environments = ["tt02", "production"];

    public static bool IsCountedEnvironment(string environment) =>
        Environments.Contains(environment, StringComparer.OrdinalIgnoreCase);
}
