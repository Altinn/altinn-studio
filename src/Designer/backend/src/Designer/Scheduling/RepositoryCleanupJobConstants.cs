namespace Altinn.Studio.Designer.Scheduling;

public static class RepositoryCleanupJobConstants
{
    public const string JobName = nameof(RepositoryCleanupJob);
    public const string TriggerName = $"{JobName}Trigger";

    /// <summary>
    /// The cron expression's time zone, so that the run starts at the same Norwegian time all year.
    /// </summary>
    public const string TimeZoneId = "Europe/Oslo";
}
