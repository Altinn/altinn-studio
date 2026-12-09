using System;
using System.Collections.Generic;
using System.Linq;
using Quartz;

namespace Altinn.Studio.Designer.Scheduling;

/// <summary>
/// The schedule and limits of <see cref="PublishedAppsCountJob"/>.
/// </summary>
public static class PublishedAppsCountJobConstants
{
    /// <summary>The name the job is registered with.</summary>
    public const string JobName = nameof(PublishedAppsCountJob);

    /// <summary>The name of the job's nightly trigger.</summary>
    public const string TriggerName = $"{JobName}Trigger";

    /// <summary>Every night at 04:00, in the server's time zone.</summary>
    public const string CronScheduleNightly = "0 0 4 * * ?";

    /// <summary>The name of the trigger that runs the job again after a failure.</summary>
    public const string RetryTriggerName = $"{JobName}RetryTrigger";

    /// <summary>The job data key of the number of retries that have run before this one.</summary>
    public const string JobDataAttemptKey = "attempt";

    /// <summary>
    /// How long to wait before each new attempt when a run fails or some service owners could not be counted.
    /// The waits grow, so a problem that takes hours to fix still gets counted the same day.
    /// </summary>
    public static readonly IReadOnlyList<TimeSpan> RetryDelays =
    [
        TimeSpan.FromMinutes(5),
        TimeSpan.FromMinutes(30),
        TimeSpan.FromMinutes(60),
        TimeSpan.FromMinutes(180),
    ];

    /// <summary>
    /// How long the counts are kept, which is also the longest period the platform view can show.
    /// </summary>
    public const int CountRetentionMonths = 120;

    /// <summary>
    /// How long the app names of a count are kept. They are only there for the next count to compare with, and
    /// are most of what the table holds.
    /// </summary>
    public const int AppNamesRetentionDays = 30;

    /// <summary>
    /// Service owners that are left out of the count. The test department's apps are for testing, and would
    /// only be noise among the apps of the real service owners.
    /// </summary>
    public static readonly IReadOnlyList<string> ExcludedServiceOwners = ["ttd"];

    /// <summary>The key the job is registered with.</summary>
    public static readonly JobKey JobKey = new(JobName);

    /// <summary>
    /// How long a run may take. The calls are made one at a time and each may wait for its retries, so the limit
    /// leaves room for many slow clusters in one night.
    /// </summary>
    public static readonly TimeSpan JobTimeout = TimeSpan.FromHours(3);

    /// <summary>
    /// The environments the platform view shows. The other test environments hold only test apps.
    /// </summary>
    public static readonly IReadOnlyList<string> Environments = ["tt02", "production"];

    /// <summary>
    /// Gets the name a counted environment is stored and read under, or null when the environment is not counted.
    /// </summary>
    public static string? CountedEnvironmentName(string environment) =>
        Environments.FirstOrDefault(e => e.Equals(environment, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Whether the platform view counts the environment.
    /// </summary>
    public static bool IsCountedEnvironment(string environment) => CountedEnvironmentName(environment) is not null;
}
