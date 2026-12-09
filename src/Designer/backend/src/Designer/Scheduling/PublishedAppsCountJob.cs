using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Altinn.Studio.Common.Telemetry;
using Altinn.Studio.Designer.Models;
using Altinn.Studio.Designer.Repository;
using Altinn.Studio.Designer.Repository.Models.PublishedApps;
using Altinn.Studio.Designer.Services.Interfaces;
using Altinn.Studio.Designer.Telemetry;
using Altinn.Studio.Designer.TypedHttpClients.RuntimeGateway;
using Microsoft.Extensions.Logging;
using Quartz;

namespace Altinn.Studio.Designer.Scheduling;

/// <summary>
/// Counts the apps each service owner has deployed from this Altinn Studio to production and TT02, as the runtime
/// gateway lists them, and stores the count of the day. The stored deployments are no substitute, since they miss
/// apps that were removed outside Altinn Studio. Read-only towards the apps.
/// </summary>
[DisallowConcurrentExecution]
public sealed class PublishedAppsCountJob : IJob
{
    private readonly IOrgService _orgService;
    private readonly IEnvironmentsService _environmentsService;
    private readonly IRuntimeGatewayClient _runtimeGatewayClient;
    private readonly IPublishedAppsRepository _publishedAppsRepository;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<PublishedAppsCountJob> _logger;

    private const string SpanCountEnvironment = "published_apps.count_environment";
    private const string ErrorTypeTimedOut = "timed_out";

    /// <summary>
    /// Initializes a new instance of the <see cref="PublishedAppsCountJob"/> class.
    /// </summary>
    public PublishedAppsCountJob(
        IOrgService orgService,
        IEnvironmentsService environmentsService,
        IRuntimeGatewayClient runtimeGatewayClient,
        IPublishedAppsRepository publishedAppsRepository,
        TimeProvider timeProvider,
        ILogger<PublishedAppsCountJob> logger
    )
    {
        _orgService = orgService;
        _environmentsService = environmentsService;
        _runtimeGatewayClient = runtimeGatewayClient;
        _publishedAppsRepository = publishedAppsRepository;
        _timeProvider = timeProvider;
        _logger = logger;
    }

    /// <inheritdoc />
    public async Task Execute(IJobExecutionContext context)
    {
        var activity = RootSpan.OfJob();
        activity?.SetAlwaysSample();

        var timeout = PublishedAppsCountJobConstants.JobTimeout;
        activity?.SetTag(ServiceTelemetry.Attributes.PublishedApps.TimeoutSeconds, timeout.TotalSeconds);
        using var timeoutCancellationTokenSource = CancellationTokenSource.CreateLinkedTokenSource(
            context.CancellationToken
        );
        timeoutCancellationTokenSource.CancelAfter(timeout);
        var cancellationToken = timeoutCancellationTokenSource.Token;

        // The attempt is stored as text, like the other job data here, so it reads back the same from the job store.
        var attempt =
            context.MergedJobDataMap.TryGetString(PublishedAppsCountJobConstants.JobDataAttemptKey, out var text)
            && int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var storedAttempt)
                ? storedAttempt
                : 0;
        activity?.SetTag(ServiceTelemetry.Attributes.PublishedApps.Attempt, attempt);

        var outcomes = new List<CountOutcome>();
        var listed = new HashSet<(string Org, string Environment)>();
        var failedServiceOwners = new HashSet<string>(StringComparer.Ordinal);
        var runFailed = true;
        try
        {
            var orgs = (await _orgService.GetOrgList(cancellationToken))
                .Orgs.Keys.Except(PublishedAppsCountJobConstants.ExcludedServiceOwners, StringComparer.Ordinal)
                .Order(StringComparer.Ordinal)
                .ToList();
            // A new attempt counts only what the earlier attempts of the day could not.
            var alreadyCounted = attempt > 0 ? await GetCountedToday(cancellationToken) : [];
            activity?.SetTag(ServiceTelemetry.Attributes.PublishedApps.ServiceOwnerCount, orgs.Count);

            foreach (var org in orgs)
            {
                IReadOnlyList<string> environments;
                try
                {
                    environments = (await _environmentsService.GetOrganizationEnvironments(org, cancellationToken))
                        .Select(e => PublishedAppsCountJobConstants.CountedEnvironmentName(e.Name))
                        .OfType<string>()
                        .Distinct(StringComparer.Ordinal)
                        .ToList();
                }
                catch (Exception ex) when (IsIsolatedFailure(ex, cancellationToken))
                {
                    _logger.LogError(ex, "Could not read the environments of {Org}; its apps are not counted.", org);
                    failedServiceOwners.Add(org);
                    continue;
                }

                foreach (var environment in environments)
                {
                    listed.Add((org, environment));
                    outcomes.Add(
                        alreadyCounted.Contains((org, environment))
                            ? CountOutcome.Skipped
                            : await CountEnvironment(org, environment, cancellationToken)
                    );
                }
            }

            outcomes.AddRange(await StoreServiceOwnersThatLeft(listed, failedServiceOwners, cancellationToken));
            runFailed = false;
            await RemoveOldAppNames(cancellationToken);
        }
        catch (OperationCanceledException ex)
            when (timeoutCancellationTokenSource.IsCancellationRequested
                && !context.CancellationToken.IsCancellationRequested
            )
        {
            activity?.SetStatus(ActivityStatusCode.Error, "Job timed out.");
            activity?.SetTag(ServiceTelemetry.Attributes.ErrorType, ErrorTypeTimedOut);
            activity?.SetTag(ServiceTelemetry.Attributes.PublishedApps.TimedOut, true);
            _logger.LogError(ex, "Counting published apps timed out after {Timeout}.", timeout);
            throw new TimeoutException($"{nameof(PublishedAppsCountJob)} timed out after {timeout}.", ex);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            activity?.SetStatus(ActivityStatusCode.Error, "Counting published apps failed.");
            activity?.SetTag(ServiceTelemetry.Attributes.ErrorType, ex.GetType().FullName);
            _logger.LogError(ex, "Counting published apps failed.");
            throw;
        }
        finally
        {
            SetOutcomeTags(activity, outcomes, failedServiceOwners.Count);
            var somethingIsNotCounted =
                runFailed || failedServiceOwners.Count > 0 || outcomes.Contains(CountOutcome.Failed);
            if (somethingIsNotCounted && !context.CancellationToken.IsCancellationRequested)
            {
                var retryScheduled = await ScheduleRetry(context, attempt);
                activity?.SetTag(ServiceTelemetry.Attributes.PublishedApps.RetryScheduled, retryScheduled);
            }
        }
    }

    private async Task<CountOutcome> CountEnvironment(
        string org,
        string environmentName,
        CancellationToken cancellationToken
    )
    {
        using var activity = ServiceTelemetry.Source.StartActivity(SpanCountEnvironment);
        activity.SetServiceOwner(org);
        activity.SetTargetEnvironment(environmentName);

        try
        {
            var countedAt = _timeProvider.GetUtcNow();
            var apps = (
                await _runtimeGatewayClient.GetAppDeployments(
                    org,
                    AltinnEnvironment.FromName(environmentName),
                    cancellationToken
                )
            )
                .Select(d => d.App)
                .Distinct(StringComparer.Ordinal)
                .ToList();

            await _publishedAppsRepository.Upsert(
                new PublishedAppsSnapshot
                {
                    Org = org,
                    Environment = environmentName,
                    CountedOn = DateOnly.FromDateTime(countedAt.UtcDateTime),
                    CountedAt = countedAt,
                    Apps = apps,
                },
                cancellationToken
            );
            activity?.SetTag(ServiceTelemetry.Attributes.PublishedApps.AppCount, apps.Count);
            return CountOutcome.Counted;
        }
        catch (Exception ex) when (IsIsolatedFailure(ex, cancellationToken))
        {
            activity?.SetStatus(ActivityStatusCode.Error, "Could not count the published apps.");
            activity?.SetTag(ServiceTelemetry.Attributes.ErrorType, ex.GetType().FullName);
            _logger.LogError(ex, "Could not count the published apps of {Org} in {Environment}.", org, environmentName);
            return CountOutcome.Failed;
        }
    }

    // The counts of the night are stored by now, so a failure here costs nothing but a table that is tidied the
    // next night instead.
    private async Task RemoveOldAppNames(CancellationToken cancellationToken)
    {
        var today = DateOnly.FromDateTime(_timeProvider.GetUtcNow().UtcDateTime);
        try
        {
            await _publishedAppsRepository.RemoveOldAppNames(
                today.AddDays(-PublishedAppsCountJobConstants.AppNamesRetentionDays),
                cancellationToken
            );
        }
        catch (Exception ex) when (IsIsolatedFailure(ex, cancellationToken))
        {
            _logger.LogError(ex, "Could not remove old app names from the counts of published apps.");
        }
    }

    private async Task<HashSet<(string Org, string Environment)>> GetCountedToday(CancellationToken cancellationToken)
    {
        var today = DateOnly.FromDateTime(_timeProvider.GetUtcNow().UtcDateTime);
        var counted = new HashSet<(string Org, string Environment)>();
        foreach (var environment in PublishedAppsCountJobConstants.Environments)
        {
            var orgs = await _publishedAppsRepository.GetCountedServiceOwners(environment, today, cancellationToken);
            counted.UnionWith(orgs.Select(org => (org, environment)));
        }

        return counted;
    }

    /// <summary>
    /// Schedules a new attempt, unless the attempts of the night are used up. The next night counts everything
    /// again either way.
    /// </summary>
    private async Task<bool> ScheduleRetry(IJobExecutionContext context, int attempt)
    {
        if (attempt >= PublishedAppsCountJobConstants.RetryDelays.Count)
        {
            _logger.LogError("Some published apps are still not counted after {Attempts} new attempts.", attempt);
            return false;
        }

        var delay = PublishedAppsCountJobConstants.RetryDelays[attempt];
        var trigger = TriggerBuilder
            .Create()
            .WithIdentity($"{PublishedAppsCountJobConstants.RetryTriggerName}-{attempt + 1}")
            .ForJob(PublishedAppsCountJobConstants.JobKey)
            .StartAt(_timeProvider.GetUtcNow().Add(delay))
            .UsingJobData(
                PublishedAppsCountJobConstants.JobDataAttemptKey,
                (attempt + 1).ToString(CultureInfo.InvariantCulture)
            )
            .Build();
        try
        {
            // The host may be stopping, and the retry should be stored anyway.
            await context.Scheduler.ScheduleJob(trigger, CancellationToken.None);
            _logger.LogWarning("Some published apps are not counted. A new attempt runs in {Delay}.", delay);
            return true;
        }
        catch (ObjectAlreadyExistsException)
        {
            return false;
        }
        catch (SchedulerException ex)
        {
            _logger.LogError(ex, "Could not schedule a new attempt at counting published apps.");
            return false;
        }
    }

    /// <summary>
    /// Stores that a service owner has no apps in an environment it is no longer listed with. The list was read
    /// without errors, so the service owner has left the environment, and there is no answer to wait for.
    /// </summary>
    private async Task<List<CountOutcome>> StoreServiceOwnersThatLeft(
        HashSet<(string Org, string Environment)> listed,
        HashSet<string> failedServiceOwners,
        CancellationToken cancellationToken
    )
    {
        var outcomes = new List<CountOutcome>();
        var countedAt = _timeProvider.GetUtcNow();
        foreach (var environment in PublishedAppsCountJobConstants.Environments)
        {
            // An environment that no service owner is listed with is missing from the list of environments, or
            // is one this Altinn Studio does not publish to. Neither says that the service owners have left.
            if (!listed.Any(entry => entry.Environment == environment))
            {
                continue;
            }

            var serviceOwnersWithApps = await _publishedAppsRepository.GetServiceOwnersWithApps(
                environment,
                cancellationToken
            );
            foreach (var org in serviceOwnersWithApps)
            {
                if (listed.Contains((org, environment)) || failedServiceOwners.Contains(org))
                {
                    continue;
                }

                await _publishedAppsRepository.Upsert(
                    new PublishedAppsSnapshot
                    {
                        Org = org,
                        Environment = environment,
                        CountedOn = DateOnly.FromDateTime(countedAt.UtcDateTime),
                        CountedAt = countedAt,
                        Apps = [],
                    },
                    cancellationToken
                );
                _logger.LogInformation(
                    "{Org} is no longer listed with {Environment}; its apps are stored as removed.",
                    org,
                    environment
                );
                outcomes.Add(CountOutcome.Removed);
            }
        }

        return outcomes;
    }

    private static void SetOutcomeTags(Activity? activity, List<CountOutcome> outcomes, int failedServiceOwners)
    {
        activity?.SetTag(
            ServiceTelemetry.Attributes.PublishedApps.EnvironmentCountedCount,
            outcomes.Count(o => o == CountOutcome.Counted)
        );
        activity?.SetTag(
            ServiceTelemetry.Attributes.PublishedApps.EnvironmentSkippedCount,
            outcomes.Count(o => o == CountOutcome.Skipped)
        );
        activity?.SetTag(
            ServiceTelemetry.Attributes.PublishedApps.EnvironmentFailedCount,
            outcomes.Count(o => o == CountOutcome.Failed)
        );
        activity?.SetTag(
            ServiceTelemetry.Attributes.PublishedApps.EnvironmentRemovedCount,
            outcomes.Count(o => o == CountOutcome.Removed)
        );
        activity?.SetTag(ServiceTelemetry.Attributes.PublishedApps.ServiceOwnerFailedCount, failedServiceOwners);
    }

    // Timeouts of individual gateway calls surface as cancellations; only the job's token aborts the run.
    private static bool IsIsolatedFailure(Exception ex, CancellationToken cancellationToken)
    {
        return ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested;
    }

    private enum CountOutcome
    {
        Counted,
        Skipped,
        Failed,
        Removed,
    }
}
