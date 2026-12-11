#nullable disable
using System;
using Altinn.Studio.Designer.Configuration;
using Altinn.Studio.Designer.Models.ContactPoints;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Quartz;
using Quartz.Impl;

namespace Altinn.Studio.Designer.Scheduling;

public static class SchedulingDependencyInjectionExtensions
{
    // These policy limits stay well within the date arithmetic range while exceeding operational needs.
    internal const int MaximumRetentionDays = 365 * 100;

    // CancellationTokenSource uses the underlying timer's maximum delay.
    internal const int MaximumTimerDelayMinutes = 71_582;
    internal const int MaximumTimerDelaySeconds = 4_294_967;

    public static IServiceCollection AddQuartzJobScheduling(
        this IServiceCollection services,
        IConfiguration configuration
    )
    {
        SchedulingSettings schedulingSettings =
            configuration.GetSection(nameof(SchedulingSettings)).Get<SchedulingSettings>() ?? new SchedulingSettings();
        ValidateSchedulingSettings(schedulingSettings);

        services.AddSingleton(schedulingSettings);
        services.AddSingleton<IAppInactivityUndeployJobQueue, AppInactivityUndeployJobQueue>();
        services.AddQuartz(configure =>
        {
            configure.AddJob<AppInactivityUndeployJob>(options =>
                options.WithIdentity(
                    AppInactivityUndeployJobConstants.JobName,
                    AppInactivityUndeployJobConstants.JobGroup
                )
            );

            configure.AddTrigger(options =>
                options
                    .ForJob(AppInactivityUndeployJobConstants.JobName, AppInactivityUndeployJobConstants.JobGroup)
                    .WithIdentity(
                        AppInactivityUndeployJobConstants.TriggerName,
                        AppInactivityUndeployJobConstants.TriggerGroup
                    )
                    .WithCronSchedule(AppInactivityUndeployJobConstants.CronScheduleNightlyMidnight)
            );

            configure.AddJob<AppActivityCollectionJob>(options =>
                options.WithIdentity(AppActivityCollectionJobConstants.JobKey).StoreDurably()
            );

            configure.AddTrigger(options =>
                options
                    .ForJob(AppActivityCollectionJobConstants.JobKey)
                    .WithIdentity(AppActivityCollectionJobConstants.TriggerName)
                    .WithCronSchedule(AppActivityCollectionJobConstants.CronScheduleNightly)
            );

            configure.AddJob<PublishedAppsCountJob>(options =>
                options.WithIdentity(PublishedAppsCountJobConstants.JobKey).StoreDurably()
            );

            configure.AddTrigger(options =>
                options
                    .ForJob(PublishedAppsCountJobConstants.JobKey)
                    .WithIdentity(PublishedAppsCountJobConstants.TriggerName)
                    .WithCronSchedule(PublishedAppsCountJobConstants.CronScheduleNightly)
            );

            configure.AddJob<ChatInactivityCleanupJob>(options =>
                options.WithIdentity(ChatInactivityCleanupJobConstants.JobName)
            );

            configure.AddTrigger(options =>
                options
                    .ForJob(ChatInactivityCleanupJobConstants.JobName)
                    .WithIdentity(ChatInactivityCleanupJobConstants.TriggerName)
                    .WithCronSchedule(ChatInactivityCleanupJobConstants.CronScheduleNightly)
            );

            configure.AddJob<LangfuseTraceCleanupJob>(options =>
                options.WithIdentity(LangfuseTraceCleanupJobConstants.JobName)
            );

            configure.AddTrigger(options =>
                options
                    .ForJob(LangfuseTraceCleanupJobConstants.JobName)
                    .WithIdentity(LangfuseTraceCleanupJobConstants.TriggerName)
                    .WithCronSchedule(LangfuseTraceCleanupJobConstants.CronScheduleNightly)
            );

            configure.AddJob<PeriodicReportJob>(options => options.WithIdentity(PeriodicReportJobConstants.JobName));

            TimeZoneInfo reportTimeZone = TimeZoneInfo.FindSystemTimeZoneById(PeriodicReportJobConstants.TimeZoneId);
            foreach ((ReportFrequency frequency, string cronSchedule) in PeriodicReportJobConstants.CronSchedules)
            {
                configure.AddTrigger(options =>
                    options
                        .ForJob(PeriodicReportJobConstants.JobName)
                        .WithIdentity(PeriodicReportJobConstants.TriggerName(frequency))
                        .UsingJobData(PeriodicReportJobConstants.FrequencyKey, frequency.ToString())
                        .WithCronSchedule(
                            cronSchedule,
                            schedule =>
                                schedule.InTimeZone(reportTimeZone).WithMisfireHandlingInstructionFireAndProceed()
                        )
                );
            }

            if (schedulingSettings.RepositoryCleanup.Enabled)
            {
                // A run killed with its pod, such as by a deploy, runs again on another pod. The rerun scans from the
                // start, with the full limits and timeout of a run.
                configure.AddJob<RepositoryCleanupJob>(options =>
                    options.WithIdentity(RepositoryCleanupJobConstants.JobName).RequestRecovery()
                );

                configure.AddTrigger(options =>
                    options
                        .ForJob(RepositoryCleanupJobConstants.JobName)
                        .WithIdentity(RepositoryCleanupJobConstants.TriggerName)
                        .WithCronSchedule(
                            schedulingSettings.RepositoryCleanup.CronExpression,
                            schedule =>
                                schedule
                                    .InTimeZone(
                                        TimeZoneInfo.FindSystemTimeZoneById(RepositoryCleanupJobConstants.TimeZoneId)
                                    )
                                    .WithMisfireHandlingInstructionDoNothing()
                        )
                );
            }

            if (schedulingSettings.UsePersistentScheduling)
            {
                PostgreSQLSettings postgresSettings = configuration
                    .GetSection(nameof(PostgreSQLSettings))
                    .Get<PostgreSQLSettings>();
                // Every start gets a new instance id, as a killed scheduler's jobs are recovered only once its id
                // stops checking in. Quartz warns that node affinity needs a stable id; it is not used here.
                configure.SchedulerId = StdSchedulerFactory.AutoGenerateInstanceId;
                configure.UsePersistentStore(s =>
                {
                    s.UseSystemTextJsonSerializer();
                    s.UsePostgres(postgresSettings.FormattedConnectionString());
                    s.UseClustering();
                });
            }
        });
        if (schedulingSettings.AddHostedService)
        {
            services.AddQuartzHostedService(q => q.WaitForJobsToComplete = true);
        }
        return services;
    }

    internal static void ValidateSchedulingSettings(SchedulingSettings schedulingSettings)
    {
        ValidateInactivityUndeployJobTimeouts(schedulingSettings.InactivityUndeployJobTimeouts);
        ValidateChatInactivityCleanup(schedulingSettings.ChatInactivityCleanup);
        ValidateRepositoryCleanup(schedulingSettings.RepositoryCleanup);
    }

    private static void ValidateInactivityUndeployJobTimeouts(InactivityUndeployJobTimeoutSettings settings)
    {
        const string SectionPath =
            $"{nameof(SchedulingSettings)}:{nameof(SchedulingSettings.InactivityUndeployJobTimeouts)}";
        ValidateRange(
            settings.RootJobMinutes,
            MaximumTimerDelayMinutes,
            $"{SectionPath}:{nameof(settings.RootJobMinutes)}"
        );
        ValidateRange(
            settings.PerOrgJobMinutes,
            MaximumTimerDelayMinutes,
            $"{SectionPath}:{nameof(settings.PerOrgJobMinutes)}"
        );
        ValidateRange(
            settings.PerAppJobMinutes,
            MaximumTimerDelayMinutes,
            $"{SectionPath}:{nameof(settings.PerAppJobMinutes)}"
        );
    }

    private static void ValidateChatInactivityCleanup(ChatInactivityCleanupSettings settings)
    {
        ValidateRange(
            settings.RetentionDays,
            MaximumRetentionDays,
            $"{nameof(SchedulingSettings)}:{nameof(SchedulingSettings.ChatInactivityCleanup)}:{nameof(settings.RetentionDays)}"
        );
    }

    private static void ValidateRepositoryCleanup(RepositoryCleanupSettings settings)
    {
        string sectionPath = $"{nameof(SchedulingSettings)}:{nameof(SchedulingSettings.RepositoryCleanup)}";
        ValidateRange(settings.RetentionDays, MaximumRetentionDays, $"{sectionPath}:{nameof(settings.RetentionDays)}");
        ValidatePositive(settings.MaxRepositoriesPerRun, $"{sectionPath}:{nameof(settings.MaxRepositoriesPerRun)}");
        ValidatePositive(settings.MaxLeftoversPerRun, $"{sectionPath}:{nameof(settings.MaxLeftoversPerRun)}");
        ValidateRange(
            settings.LeftoverGracePeriodHours,
            MaximumRetentionDays * 24,
            $"{sectionPath}:{nameof(settings.LeftoverGracePeriodHours)}"
        );
        ValidatePositive(settings.DeletionRetryAttempts, $"{sectionPath}:{nameof(settings.DeletionRetryAttempts)}");
        ValidatePositive(
            settings.DeletionRetryDelayMilliseconds,
            $"{sectionPath}:{nameof(settings.DeletionRetryDelayMilliseconds)}"
        );
        ValidateRange(
            settings.LockTimeoutSeconds,
            MaximumTimerDelaySeconds,
            $"{sectionPath}:{nameof(settings.LockTimeoutSeconds)}"
        );
        ValidateRange(
            settings.JobTimeoutMinutes,
            MaximumTimerDelayMinutes,
            $"{sectionPath}:{nameof(settings.JobTimeoutMinutes)}"
        );
        ValidatePositive(
            settings.RepackLooseObjectThreshold,
            $"{sectionPath}:{nameof(settings.RepackLooseObjectThreshold)}"
        );
        ValidatePositive(settings.RepackPackThreshold, $"{sectionPath}:{nameof(settings.RepackPackThreshold)}");
        ValidatePositive(settings.MaxRepacksPerRun, $"{sectionPath}:{nameof(settings.MaxRepacksPerRun)}");
        ValidateRange(
            settings.RepackTimeoutMinutes,
            MaximumTimerDelayMinutes,
            $"{sectionPath}:{nameof(settings.RepackTimeoutMinutes)}"
        );
        if (!CronExpression.IsValidExpression(settings.CronExpression))
        {
            throw new InvalidOperationException(
                $"{sectionPath}:{nameof(settings.CronExpression)} must be a valid Quartz cron expression."
            );
        }
    }

    private static void ValidatePositive(int value, string settingPath)
    {
        if (value <= 0)
        {
            throw new InvalidOperationException($"{settingPath} must be greater than zero.");
        }
    }

    private static void ValidateRange(int value, int maximum, string settingPath)
    {
        ValidatePositive(value, settingPath);
        if (value > maximum)
        {
            throw new InvalidOperationException($"{settingPath} must be less than or equal to {maximum}.");
        }
    }
}
