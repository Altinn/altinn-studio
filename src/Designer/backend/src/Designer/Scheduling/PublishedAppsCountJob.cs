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
using Quartz;

namespace Altinn.Studio.Designer.Scheduling;

/// <summary>
/// Counts the apps that run in each service owner's environments, as the runtime gateway lists them, and stores
/// the count of the day. The stored deployments are no substitute, since they miss apps that were removed
/// outside Altinn Studio. Read-only towards the apps.
/// </summary>
[DisallowConcurrentExecution]
public class PublishedAppsCountJob : IJob
{
    private readonly IOrgService _orgService;
    private readonly IEnvironmentsService _environmentsService;
    private readonly IRuntimeGatewayClient _runtimeGatewayClient;
    private readonly IPublishedAppsRepository _publishedAppsRepository;
    private readonly TimeProvider _timeProvider;

    public PublishedAppsCountJob(
        IOrgService orgService,
        IEnvironmentsService environmentsService,
        IRuntimeGatewayClient runtimeGatewayClient,
        IPublishedAppsRepository publishedAppsRepository,
        TimeProvider timeProvider
    )
    {
        _orgService = orgService;
        _environmentsService = environmentsService;
        _runtimeGatewayClient = runtimeGatewayClient;
        _publishedAppsRepository = publishedAppsRepository;
        _timeProvider = timeProvider;
    }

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
        var failedServiceOwners = 0;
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
                        .Select(e => e.Name)
                        .Where(PublishedAppsCountJobConstants.IsCountedEnvironment)
                        .ToList();
                }
                catch (Exception ex) when (IsIsolatedFailure(ex, cancellationToken))
                {
                    activity?.AddException(ex);
                    failedServiceOwners++;
                    continue;
                }

                foreach (var environment in environments)
                {
                    outcomes.Add(await CountEnvironmentAsync(org, environment, cancellationToken));
                }
            }
        }
        catch (OperationCanceledException ex)
            when (timeoutCancellationTokenSource.IsCancellationRequested
                && !context.CancellationToken.IsCancellationRequested
            )
        {
            activity?.SetStatus(ActivityStatusCode.Error, "Job timed out.");
            activity?.AddException(ex);
            activity?.SetTag(ServiceTelemetry.Attributes.PublishedApps.TimedOut, true);
            throw new TimeoutException($"{nameof(PublishedAppsCountJob)} timed out after {timeout}.", ex);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            activity?.SetStatus(ActivityStatusCode.Error);
            activity?.AddException(ex);
            throw;
        }
        finally
        {
            SetOutcomeTags(activity, outcomes, failedServiceOwners);
        }
    }

    private async Task<CountOutcome> CountEnvironmentAsync(
        string org,
        string environmentName,
        CancellationToken cancellationToken
    )
    {
        using var activity = ServiceTelemetry.Source.StartActivity($"{nameof(PublishedAppsCountJob)}.CountEnvironment");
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

            // An empty list while apps were counted last time is more likely a gateway problem than everything
            // being taken down at once, and storing it would count every app as removed and then as published
            // again. A service owner that really has no apps left drops out of the view when its last count
            // gets too old.
            if (
                apps.Count == 0
                && await _publishedAppsRepository.GetLatestAppCountAsync(org, environmentName, cancellationToken) > 0
            )
            {
                activity?.SetTag(ServiceTelemetry.Attributes.PublishedApps.CountSkipReason, "no_deployments_listed");
                return CountOutcome.Skipped;
            }

            await _publishedAppsRepository.UpsertAsync(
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
            activity?.SetStatus(ActivityStatusCode.Error);
            activity?.AddException(ex);
            activity?.SetTag(ServiceTelemetry.Attributes.PublishedApps.CountSkipReason, "count_failed");
            return CountOutcome.Failed;
        }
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
    }
}
