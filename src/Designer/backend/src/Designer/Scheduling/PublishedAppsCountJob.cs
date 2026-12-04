using System;
using System.Collections.Generic;
using System.Diagnostics;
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
    private const string SkipReasonNoDeploymentsListed = "no_deployments_listed";
    private const string SkipReasonCountFailed = "count_failed";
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

        var outcomes = new List<CountOutcome>();
        var listed = new HashSet<(string Org, string Environment)>();
        var failedServiceOwners = new HashSet<string>(StringComparer.Ordinal);
        try
        {
            var orgs = (await _orgService.GetOrgList(cancellationToken))
                .Orgs.Keys.Order(StringComparer.Ordinal)
                .ToList();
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
                    outcomes.Add(await CountEnvironment(org, environment, cancellationToken));
                }
            }

            outcomes.AddRange(await StoreServiceOwnersThatLeft(listed, failedServiceOwners, cancellationToken));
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

            var countedOn = DateOnly.FromDateTime(countedAt.UtcDateTime);

            // An empty list right after apps were counted may be a cluster that is being rebuilt, and storing it
            // would count every app as removed and then as published again. The list has to stay empty for some
            // nights before the service owner is stored as having no apps.
            if (apps.Count == 0)
            {
                var latest = await _publishedAppsRepository.GetLatestCount(org, environmentName, cancellationToken);
                if (
                    latest is { AppCount: > 0 }
                    && countedOn.DayNumber - latest.CountedOn.DayNumber
                        < PublishedAppsCountJobConstants.EmptyListConfirmNights
                )
                {
                    activity?.SetTag(
                        ServiceTelemetry.Attributes.PublishedApps.CountSkipReason,
                        SkipReasonNoDeploymentsListed
                    );
                    return CountOutcome.Skipped;
                }
            }

            await _publishedAppsRepository.Upsert(
                new PublishedAppsSnapshot
                {
                    Org = org,
                    Environment = environmentName,
                    CountedOn = countedOn,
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
            activity?.SetTag(ServiceTelemetry.Attributes.PublishedApps.CountSkipReason, SkipReasonCountFailed);
            _logger.LogError(ex, "Could not count the published apps of {Org} in {Environment}.", org, environmentName);
            return CountOutcome.Failed;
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
