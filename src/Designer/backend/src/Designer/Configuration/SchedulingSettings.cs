using System;

namespace Altinn.Studio.Designer.Configuration;

public class SchedulingSettings
{
    public bool UsePersistentScheduling { get; set; } = true;
    public bool AddHostedService { get; set; } = true;
    public InactivityUndeployJobTimeoutSettings InactivityUndeployJobTimeouts { get; set; } = new();
    public ChatInactivityCleanupSettings ChatInactivityCleanup { get; set; } = new();
    public RepositoryCleanupSettings RepositoryCleanup { get; set; } = new();
}

public class InactivityUndeployJobTimeoutSettings
{
    public int RootJobMinutes { get; set; } = 2;
    public int PerOrgJobMinutes { get; set; } = 15;
    public int PerAppJobMinutes { get; set; } = 10;

    public TimeSpan RootJobTimeout => TimeSpan.FromMinutes(RootJobMinutes);
    public TimeSpan PerOrgJobTimeout => TimeSpan.FromMinutes(PerOrgJobMinutes);
    public TimeSpan PerAppJobTimeout => TimeSpan.FromMinutes(PerAppJobMinutes);
}

public class ChatInactivityCleanupSettings
{
    public int RetentionDays { get; set; } = 90;
}

public class RepositoryCleanupSettings
{
    public bool Enabled { get; set; }
    public int RetentionDays { get; set; } = 90;
    public int MaxRepositoriesPerRun { get; set; } = 200;

    /// <summary>
    /// How many leftover folders, renamed for deletion or kept as backups, one run deletes at most.
    /// </summary>
    public int MaxLeftoversPerRun { get; set; } = 500;

    /// <summary>
    /// How long after a folder is renamed for deletion the cleanup deletes it, if its background deletion has not.
    /// </summary>
    public int LeftoverGracePeriodHours { get; set; } = 24;
    public int DeletionRetryAttempts { get; set; } = 3;
    public int DeletionRetryDelayMilliseconds { get; set; } = 1000;
    public int LockTimeoutSeconds { get; set; } = 5;
    public int JobTimeoutMinutes { get; set; } = 120;
    public string CronExpression { get; set; } = "0 0 0 * * ?";

    /// <summary>
    /// Git's <c>gc.auto</c> for the clones: how many loose objects a clone has before the cleanup runs git gc in it.
    /// Git's own default, 6700, suits a local disk. On a network share each loose object costs a round trip.
    /// </summary>
    public int GcAutoThreshold { get; set; } = 256;

    /// <summary>
    /// Git's <c>gc.autoPackLimit</c> for the clones: how many packs a clone has before the cleanup runs git gc in it.
    /// </summary>
    public int GcAutoPackLimit { get; set; } = 10;

    /// <summary>
    /// How many clones one run runs git gc in at most.
    /// </summary>
    public int MaxGcPerRun { get; set; } = 50;
    public int GcTimeoutMinutes { get; set; } = 30;

    public TimeSpan RetentionPeriod => TimeSpan.FromDays(RetentionDays);
    public TimeSpan LeftoverGracePeriod => TimeSpan.FromHours(LeftoverGracePeriodHours);
    public TimeSpan LockTimeout => TimeSpan.FromSeconds(LockTimeoutSeconds);
    public TimeSpan JobTimeout => TimeSpan.FromMinutes(JobTimeoutMinutes);
    public TimeSpan DeletionRetryDelay => TimeSpan.FromMilliseconds(DeletionRetryDelayMilliseconds);
    public TimeSpan GcTimeout => TimeSpan.FromMinutes(GcTimeoutMinutes);
}
