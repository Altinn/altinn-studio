using System;
using Quartz;

namespace Altinn.Studio.Designer.Scheduling;

public static class InstallRetryNoticeJobConstants
{
    public static class Arguments
    {
        public const string Org = "org";
        public const string App = "app";
        public const string BuildId = "buildId";
        public const string Environment = "environment";
    }

    public const string Group = "InstallRetryNoticeGroup";

    /// <summary>
    /// How long an app's first install may keep failing before the service owner hears about it. A failure that a
    /// later attempt soon fixes, such as while the cluster adds a node, sends no notice.
    /// </summary>
    public static readonly TimeSpan NoticeAfter = TimeSpan.FromMinutes(30);

    /// <summary>
    /// One per deploy, so the first failed attempt schedules the notice and later attempts find it scheduled.
    /// </summary>
    public static JobKey JobKey(string org, string app, string buildId) =>
        new($"{nameof(InstallRetryNoticeJob)}-{org}-{app}-{buildId}", Group);

    public static TriggerKey TriggerKey(string org, string app, string buildId) =>
        new($"{nameof(InstallRetryNoticeJob)}-{org}-{app}-{buildId}", Group);
}
