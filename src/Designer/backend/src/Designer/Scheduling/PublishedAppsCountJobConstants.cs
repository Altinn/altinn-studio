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

    /// <summary>
    /// The nights in a row a service owner must have no apps listed before the empty list is stored.
    /// </summary>
    public const int EmptyListConfirmNights = 3;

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
