#nullable disable
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Altinn.Platform.Storage.Interface.Enums;
using Altinn.Studio.Common.Telemetry;
using Altinn.Studio.Designer.Configuration;
using Altinn.Studio.Designer.Events;
using Altinn.Studio.Designer.Helpers;
using Altinn.Studio.Designer.Infrastructure.Models;
using Altinn.Studio.Designer.Models;
using Altinn.Studio.Designer.Repository;
using Altinn.Studio.Designer.Repository.Models;
using Altinn.Studio.Designer.Services.Interfaces;
using Altinn.Studio.Designer.Services.Interfaces.GitOps;
using Altinn.Studio.Designer.Services.Locking;
using Altinn.Studio.Designer.Services.Models;
using Altinn.Studio.Designer.Telemetry;
using Altinn.Studio.Designer.TypedHttpClients.AzureDevOps;
using Altinn.Studio.Designer.TypedHttpClients.AzureDevOps.Models;
using Altinn.Studio.Designer.ViewModels.Request;
using Altinn.Studio.Designer.ViewModels.Response;
using MediatR;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Hosting;

namespace Altinn.Studio.Designer.Services.Implementation;

/// <summary>
/// Implementation of the business logic
/// </summary>
public class DeploymentService : IDeploymentService
{
    // Avoid duplicate undeploy runs while still allowing recovery from stale stuck decommissions.
    private static readonly TimeSpan s_pendingDecommissionSkipThreshold = TimeSpan.FromMinutes(10);

    private readonly IAzureDevOpsBuildClient _azureDevOpsBuildClient;
    private readonly IDeploymentRepository _deploymentRepository;
    private readonly IDeployEventRepository _deployEventRepository;
    private readonly IReleaseRepository _releaseRepository;
    private readonly AzureDevOpsSettings _azureDevOpsSettings;
    private readonly HttpContext _httpContext;
    private readonly IApplicationInformationService _applicationInformationService;
    private readonly IEnvironmentsService _environmentsService;
    private readonly IPublisher _mediatr;
    private readonly GeneralSettings _generalSettings;
    private readonly GitOpsSettings _gitOpsSettings;
    private readonly TimeProvider _timeProvider;
    private readonly IGitOpsConfigurationManager _gitOpsConfigurationManager;
    private readonly IApiKeyService _apiKeyService;
    private readonly INotificationService _notificationService;
    private readonly IHostEnvironment _hostEnvironment;
    private readonly AppDeployMetrics _metrics;
    private readonly ILockService _lockService;

    /// <summary>
    /// Constructor
    /// </summary>
    public DeploymentService(
        AzureDevOpsSettings azureDevOpsOptions,
        IAzureDevOpsBuildClient azureDevOpsBuildClient,
        IHttpContextAccessor httpContextAccessor,
        IDeploymentRepository deploymentRepository,
        IDeployEventRepository deployEventRepository,
        IReleaseRepository releaseRepository,
        IEnvironmentsService environmentsService,
        IApplicationInformationService applicationInformationService,
        IPublisher mediatr,
        GeneralSettings generalSettings,
        TimeProvider timeProvider,
        IGitOpsConfigurationManager gitOpsConfigurationManager,
        IApiKeyService apiKeyService,
        INotificationService notificationService,
        IHostEnvironment hostEnvironment,
        AppDeployMetrics metrics,
        ILockService lockService,
        GitOpsSettings gitOpsSettings = null
    )
    {
        _azureDevOpsBuildClient = azureDevOpsBuildClient;
        _deploymentRepository = deploymentRepository;
        _deployEventRepository = deployEventRepository;
        _releaseRepository = releaseRepository;
        _applicationInformationService = applicationInformationService;
        _environmentsService = environmentsService;
        _azureDevOpsSettings = azureDevOpsOptions;
        _httpContext = httpContextAccessor.HttpContext;
        _mediatr = mediatr;
        _generalSettings = generalSettings;
        _gitOpsSettings = gitOpsSettings ?? new GitOpsSettings();
        _timeProvider = timeProvider;
        _gitOpsConfigurationManager = gitOpsConfigurationManager;
        _apiKeyService = apiKeyService;
        _notificationService = notificationService;
        _hostEnvironment = hostEnvironment;
        _metrics = metrics;
        _lockService = lockService;
    }

    /// <inheritdoc/>
    public async Task<DeploymentEntity> CreateAsync(
        AltinnAuthenticatedRepoEditingContext authenticatedContext,
        DeploymentModel deployment
    )
    {
        var cancellationToken = _httpContext?.RequestAborted ?? CancellationToken.None;
        cancellationToken.ThrowIfCancellationRequested();
        await using IAsyncDisposable _ = await LockOrg(
            authenticatedContext.Org,
            LockTimeouts.Request,
            cancellationToken
        );

        var traceContext = GetCurrentTraceContext();
        DeploymentEntity deploymentEntity = new();
        deploymentEntity.PopulateBaseProperties(authenticatedContext.Org, authenticatedContext.Repo, _httpContext);
        deploymentEntity.TagName = deployment.TagName;
        deploymentEntity.EnvName = deployment.EnvName;

        ReleaseEntity release = await _releaseRepository.GetSucceededReleaseFromDb(
            authenticatedContext.Org,
            authenticatedContext.Repo,
            deploymentEntity.TagName
        );

        // The status is committed to applicationmetadata.json when the release is built, so the app image has it.
        // Releases built before that have no status, and fall back to the environment's default. A status that a
        // release cannot carry, such as a hand-written Withdrawn, also falls back, since only an undeploy may
        // withdraw the app.
        AppStatus? committedAppStatus = await _applicationInformationService.GetAppStatusAsync(
            authenticatedContext.Org,
            authenticatedContext.Repo,
            release.TargetCommitish
        );
        AppStatus appStatus =
            committedAppStatus?.IsReleaseStatus() == true
                ? committedAppStatus.Value
                : GetDefaultAppStatus(deployment.EnvName);

        await _applicationInformationService.UpdateApplicationMetadataAndPoliciesAsync(
            authenticatedContext.Org,
            authenticatedContext.Repo,
            release.TargetCommitish,
            deployment.EnvName,
            appStatus
        );

        var registryResult = await _applicationInformationService.PublishToResourceRegistryAsync(
            authenticatedContext.Org,
            authenticatedContext.Repo,
            release.TargetCommitish,
            deployment.EnvName,
            appStatus
        );

        deploymentEntity = await _deploymentRepository.Create(deploymentEntity);

        await _deployEventRepository.AddBySequenceNoAsync(
            deploymentEntity.SequenceNo,
            new DeployEvent
            {
                EventType = registryResult.Succeeded
                    ? DeployEventType.ResourceRegistryPublishSucceeded
                    : DeployEventType.ResourceRegistryPublishFailed,
                Message = registryResult.Succeeded
                    ? "Published to Resource Registry"
                    : $"Resource Registry publish failed: {registryResult.ErrorMessage}",
                Timestamp = _timeProvider.GetUtcNow(),
            }
        );

        // NOTE: these codepaths are sensitive to leaving partial state/progress if the user/caller
        // cancels the request, but we prefer to at least attempt completion once we've started mutating state
        // This particular multi-step process can start mutating state via `AddAppToGitOpsRepoIfNotExists`
        cancellationToken = CancellationToken.None;

        bool shouldPushSyncRootImage = await AddAppToGitOpsRepoIfNotExists(
            authenticatedContext,
            AltinnRepoName.FromName(authenticatedContext.Repo),
            AltinnEnvironment.FromName(deployment.EnvName)
        );

        Build queuedBuild = await QueueDeploymentBuild(
            release,
            deploymentEntity,
            deployment.EnvName,
            shouldPushSyncRootImage,
            traceContext.TraceParent,
            traceContext.TraceState,
            cancellationToken
        );
        Activity.Current.SetAppDeployBuild(queuedBuild.Id.ToString());
        _metrics.RecordQueued(
            authenticatedContext.Org,
            PipelineType.Deploy,
            deployment.EnvName,
            AppDeployTrigger.Manual
        );

        deploymentEntity.Build = new BuildEntity
        {
            Id = queuedBuild.Id.ToString(),
            Status = queuedBuild.Status,
            Started = queuedBuild.StartTime,
        };
        await _deploymentRepository.Update(deploymentEntity);

        await _deployEventRepository.AddBySequenceNoAsync(
            deploymentEntity.SequenceNo,
            new DeployEvent
            {
                EventType = DeployEventType.PipelineScheduled,
                Message = $"Pipeline {queuedBuild.Id} scheduled",
                Timestamp = _timeProvider.GetUtcNow(),
            }
        );

        await PublishDeploymentPipelineQueued(
            AltinnRepoEditingContext.FromOrgRepoDeveloper(
                authenticatedContext.Org,
                authenticatedContext.Repo,
                deploymentEntity.CreatedBy
            ),
            queuedBuild,
            PipelineType.Deploy,
            deployment.EnvName,
            traceContext.TraceParent,
            traceContext.TraceState
        );
        return deploymentEntity;
    }

    // An organization's deployments share its GitOps repository and the image that is published from it, so they are done
    // one at a time.
    private async Task<IAsyncDisposable> LockOrg(string org, TimeSpan timeout, CancellationToken cancellationToken) =>
        await _lockService.LockOrg(AltinnOrgContext.FromOrg(org), timeout, cancellationToken);

    private static AppStatus GetDefaultAppStatus(string envName) =>
        IsProductionEnvironment(envName) ? AppStatus.Completed : AppStatus.UnderDevelopment;

    // Designer names the production environment "production", while AltinnEnvironment expects "prod"
    private static bool IsProductionEnvironment(string envName) =>
        envName.Equals("production", StringComparison.OrdinalIgnoreCase)
        || AltinnEnvironment.FromName(envName).IsProd();

    private async Task<bool> AddAppToGitOpsRepoIfNotExists(
        AltinnAuthenticatedRepoEditingContext authenticatedContext,
        AltinnRepoName app,
        AltinnEnvironment environment
    )
    {
        AltinnOrgEditingContext orgContext = authenticatedContext.OrgEditingContext;
        AltinnRepoEditingContext repoContext = AltinnRepoEditingContext.FromOrgRepoDeveloper(
            orgContext.Org,
            app.Name,
            orgContext.Developer
        );

        await _gitOpsConfigurationManager.EnsureGitOpsConfigurationExistsAsync(orgContext, environment);

        bool appAlreadyExists = await _gitOpsConfigurationManager.AppExistsInGitOpsConfigurationAsync(
            orgContext,
            app,
            environment
        );

        if (appAlreadyExists)
        {
            return false;
        }

        await _gitOpsConfigurationManager.AddAppToGitOpsConfigurationAsync(repoContext, environment);

        _gitOpsConfigurationManager.PersistGitOpsConfiguration(orgContext, environment);
        return true;
    }

    /// <inheritdoc/>
    /// TODO: https://github.com/Altinn/altinn-studio/issues/11377
    public async Task<SearchResults<DeploymentEntity>> GetAsync(
        string org,
        string app,
        DocumentQueryModel query,
        CancellationToken cancellationToken = default
    )
    {
        cancellationToken.ThrowIfCancellationRequested();
        List<DeploymentEntity> deploymentEntities = (await _deploymentRepository.Get(org, app, query)).ToList();

        IEnumerable<EnvironmentModel> environments = await _environmentsService.GetOrganizationEnvironments(
            org,
            cancellationToken
        );
        List<string> environmentNames = environments.Select(environment => environment.Name).ToList();

        return new SearchResults<DeploymentEntity>
        {
            Results = deploymentEntities.Where(item => environmentNames.Contains(item.EnvName)).ToList(),
        };
    }

    public async Task UndeployAsync(
        AltinnAuthenticatedRepoEditingContext authenticatedContext,
        string env,
        CancellationToken cancellationToken = default
    )
    {
        await using IAsyncDisposable _ = await LockOrg(
            authenticatedContext.Org,
            LockTimeouts.Request,
            cancellationToken
        );
        var (token, authHeaderName) = await GetDeployTokenAsync(authenticatedContext.Developer);
        await UndeployInternalAsync(
            authenticatedContext,
            env,
            token,
            authHeaderName,
            AppDeployTrigger.Manual,
            cancellationToken
        );
    }

    public async Task UndeploySystemAsync(
        AltinnRepoEditingContext editingContext,
        string env,
        CancellationToken cancellationToken = default
    )
    {
        // No user waits for this, so it waits for as long as its caller lets it.
        await using IAsyncDisposable _ = await LockOrg(editingContext.Org, Timeout.InfiniteTimeSpan, cancellationToken);
        // Only the nightly undeploy of inactive apps undeploys on Designer's own behalf.
        await UndeployInternalAsync(
            editingContext,
            env,
            _gitOpsSettings.BotPersonalAccessToken,
            appAuthHeaderName: null,
            AppDeployTrigger.Inactivity,
            cancellationToken
        );
    }

    private async Task UndeployInternalAsync(
        AltinnRepoEditingContext editingContext,
        string env,
        string appDeployToken,
        string appAuthHeaderName,
        AppDeployTrigger trigger,
        CancellationToken cancellationToken
    )
    {
        Guard.AssertValidEnvironmentName(env);
        cancellationToken.ThrowIfCancellationRequested();
        // The undeploy's durations start here, before the GitOps change and the queue request, as a deploy's do.
        DateTime requested = _timeProvider.GetUtcNow().UtcDateTime;
        if (await ShouldSkipUndeployAsync(editingContext, env))
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(appDeployToken))
        {
            throw new InvalidOperationException("A deploy token is required for GitOps undeploy.");
        }

        // NOTE: these codepaths are sensitive to leaving partial state/progress if the user/caller
        // cancels the request, but we prefer to at least attempt completion once we've started mutating state
        // This particular multi-step process can start mutating state via `RemoveAppFromGitOpsRepoIfExists`
        cancellationToken = CancellationToken.None;

        await RemoveAppFromGitOpsRepoIfExists(editingContext, env);

        // find the deployed tag
        DeploymentEntity lastDeployed = await _deploymentRepository.GetLastDeployed(
            editingContext.Org,
            editingContext.Repo,
            env
        );

        var traceContext = GetCurrentTraceContext();
        GitOpsManagementBuildParameters gitOpsManagementBuildParameters = new()
        {
            AppOwner = editingContext.Org,
            AppRepo = editingContext.Repo,
            AppEnvironment = env,
            AltinnStudioHostname = _generalSettings.HostName,
            AppDeployToken = appDeployToken,
            AppAuthHeaderName = appAuthHeaderName,
            GiteaEnvironment = $"{_generalSettings.HostName}/repos",
            TraceParent = traceContext.TraceParent,
            TraceState = traceContext.TraceState,
        };

        var build = await _azureDevOpsBuildClient.QueueAsync(
            gitOpsManagementBuildParameters,
            _azureDevOpsSettings.GitOpsManagerDefinitionId,
            cancellationToken
        );
        Activity.Current.SetAppDeployBuild(build.Id.ToString());
        _metrics.RecordQueued(editingContext.Org, PipelineType.Undeploy, env, trigger);

        DeploymentEntity deploymentEntity = new()
        {
            EnvName = env,
            DeploymentType = DeploymentType.Decommission,
            TagName = lastDeployed.TagName,
            Build = new BuildEntity
            {
                Id = build.Id.ToString(),
                Status = build.Status,
                Started = build.StartTime,
            },
        };
        deploymentEntity.PopulateBaseProperties(editingContext, _timeProvider);
        deploymentEntity.Created = requested;

        await _deploymentRepository.Create(deploymentEntity);

        await _deployEventRepository.AddAsync(
            editingContext.Org,
            deploymentEntity.Build.Id,
            new DeployEvent
            {
                EventType = DeployEventType.PipelineScheduled,
                Message = $"Undeploy pipeline {build.Id} scheduled",
                Timestamp = _timeProvider.GetUtcNow(),
            }
        );

        await PublishDeploymentPipelineQueued(
            editingContext,
            build,
            PipelineType.Undeploy,
            env,
            traceContext.TraceParent,
            traceContext.TraceState
        );
    }

    private async Task<bool> ShouldSkipUndeployAsync(AltinnRepoEditingContext editingContext, string env)
    {
        var pendingDecommission = await _deploymentRepository.GetPendingDecommission(
            editingContext.Org,
            editingContext.Repo,
            env
        );
        if (pendingDecommission is not null)
        {
            DateTime nowUtc = _timeProvider.GetUtcNow().UtcDateTime;
            // The age counts from when the pending undeploy's pipeline was queued. Created is earlier: the undeploy's
            // durations start when Designer starts it, before the GitOps change and the queue request.
            DateTime pendingQueuedUtc =
                pendingDecommission
                    .Events?.FirstOrDefault(e => e.EventType == DeployEventType.PipelineScheduled)
                    ?.Timestamp.UtcDateTime
                ?? NormalizeToUtc(pendingDecommission.Created);
            TimeSpan pendingAge = nowUtc - pendingQueuedUtc;
            bool shouldSkip = pendingAge >= TimeSpan.Zero && pendingAge <= s_pendingDecommissionSkipThreshold;

            if (shouldSkip)
            {
                SetPendingDecommissionTags(pendingDecommission, pendingAge);
                Activity.Current?.SetTag(
                    ServiceTelemetry.Attributes.Undeploy.SkipReason,
                    "pending_decommission_recent"
                );
                return true;
            }

            SetPendingDecommissionTags(pendingDecommission, pendingAge);
            Activity.Current?.SetTag(ServiceTelemetry.Attributes.Undeploy.StalePendingDecommissionIgnored, true);
        }

        return false;
    }

    private static void SetPendingDecommissionTags(DeploymentEntity pendingDecommission, TimeSpan pendingAge)
    {
        Activity activity = Activity.Current;
        activity.SetAppDeployBuild(pendingDecommission.Build?.Id);
        activity?.SetTag(ServiceTelemetry.Attributes.Undeploy.PendingAgeSeconds, pendingAge.TotalSeconds);
        activity?.SetTag(
            ServiceTelemetry.Attributes.Undeploy.PendingSkipThresholdSeconds,
            s_pendingDecommissionSkipThreshold.TotalSeconds
        );
    }

    private static DateTime NormalizeToUtc(DateTime value) =>
        value.Kind switch
        {
            DateTimeKind.Utc => value,
            DateTimeKind.Local => value.ToUniversalTime(),
            DateTimeKind.Unspecified => DateTime.SpecifyKind(value, DateTimeKind.Utc),
            _ => value,
        };

    private async Task RemoveAppFromGitOpsRepoIfExists(AltinnRepoEditingContext editingContext, string env)
    {
        var orgContext = AltinnOrgEditingContext.FromOrgDeveloper(editingContext.Org, editingContext.Developer);

        if (!await _gitOpsConfigurationManager.GitOpsConfigurationExistsAsync(orgContext))
        {
            return;
        }
        var environment = AltinnEnvironment.FromName(env);
        await _gitOpsConfigurationManager.EnsureGitOpsConfigurationExistsAsync(orgContext, environment);

        var appName = AltinnRepoName.FromName(editingContext.Repo);

        bool appExistsInGitOps = await _gitOpsConfigurationManager.AppExistsInGitOpsConfigurationAsync(
            orgContext,
            appName,
            environment
        );

        if (!appExistsInGitOps)
        {
            return;
        }

        await _gitOpsConfigurationManager.RemoveAppFromGitOpsEnvironmentConfigurationAsync(editingContext, environment);
        _gitOpsConfigurationManager.PersistGitOpsConfiguration(orgContext, environment);
    }

    private async Task PublishDeploymentPipelineQueued(
        AltinnRepoEditingContext editingContext,
        Build build,
        PipelineType pipelineType,
        string environment,
        string traceParent,
        string traceState
    ) =>
        await _mediatr.Publish(
            new DeploymentPipelineQueued
            {
                EditingContext = editingContext,
                BuildId = build.Id,
                PipelineType = pipelineType,
                Environment = environment,
                TraceParent = traceParent,
                TraceState = traceState,
            }
        );

    /// <inheritdoc/>
    public async Task PublishSyncRootAsync(
        AltinnOrgEditingContext editingContext,
        AltinnEnvironment environment,
        CancellationToken cancellationToken = default
    )
    {
        cancellationToken.ThrowIfCancellationRequested();
        await using IAsyncDisposable _ = await LockOrg(editingContext.Org, LockTimeouts.Request, cancellationToken);
        // NOTE: these codepaths are sensitive to leaving partial state/progress if the user/caller
        // cancels the request, but we prefer to atleast attempt the completion once we've started mutating some state
        // This particular multi-step process starts mutating state by queuing the ADO build
        cancellationToken = CancellationToken.None;
        var traceContext = GetCurrentTraceContext();
        var (deployToken, authHeaderName) = await GetDeployTokenAsync(editingContext.Developer);
        GitOpsManagementBuildParameters buildParameters = new()
        {
            AppOwner = editingContext.Org,
            AppEnvironment = environment.Name,
            AltinnStudioHostname = _generalSettings.HostName,
            AppDeployToken = deployToken,
            AppAuthHeaderName = authHeaderName,
            GiteaEnvironment = $"{_generalSettings.HostName}/repos",
            TraceParent = traceContext.TraceParent,
            TraceState = traceContext.TraceState,
        };

        await _azureDevOpsBuildClient.QueueAsync(
            buildParameters,
            _azureDevOpsSettings.GitOpsManagerDefinitionId,
            cancellationToken
        );
    }

    private async Task<Build> QueueDeploymentBuild(
        ReleaseEntity release,
        DeploymentEntity deploymentEntity,
        string envName,
        bool shouldPushSyncRootImage,
        string traceParent,
        string traceState,
        CancellationToken cancellationToken
    )
    {
        var (deployToken, authHeaderName) = await GetDeployTokenAsync(deploymentEntity.CreatedBy);
        QueueBuildParameters queueBuildParameters = new()
        {
            AppCommitId = release.TargetCommitish,
            AppOwner = deploymentEntity.Org,
            AppRepo = deploymentEntity.App,
            AppEnvironment = deploymentEntity.EnvName,
            Hostname = await _environmentsService.GetHostNameByEnvName(envName),
            TagName = deploymentEntity.TagName,
            DeploymentId = deploymentEntity.SequenceNo.ToString(),
            GiteaEnvironment = $"{_generalSettings.HostName}/repos",
            AppDeployToken = deployToken,
            AppAuthHeaderName = authHeaderName,
            AltinnStudioHostname = _generalSettings.HostName,
            TraceParent = traceParent,
            TraceState = traceState,
        };
        if (shouldPushSyncRootImage)
        {
            queueBuildParameters.PushSyncRootGitopsImage = "true";
        }

        return await _azureDevOpsBuildClient.QueueAsync(
            queueBuildParameters,
            _azureDevOpsSettings.GitOpsManagerDefinitionId,
            cancellationToken
        );
    }

    private async Task<(string Token, string AuthHeaderName)> GetDeployTokenAsync(string username)
    {
        var (rawKey, _) = await _apiKeyService.CreateAsync(
            username,
            $"deploy-{Guid.NewGuid()}",
            Altinn.Studio.Designer.Models.ApiKey.ApiKeyType.System,
            _timeProvider.GetUtcNow().AddHours(1)
        );
        return (rawKey, "X-Api-Key");
    }

    private static (string TraceParent, string TraceState) GetCurrentTraceContext()
    {
        var activity = Activity.Current;
        if (activity is null || activity.IdFormat != ActivityIdFormat.W3C)
        {
            return (null, null);
        }

        activity.SetAlwaysSample();

        var traceParent = activity.Id;
        if (string.IsNullOrWhiteSpace(traceParent))
        {
            return (null, null);
        }

        var traceState = string.IsNullOrWhiteSpace(activity.TraceStateString) ? null : activity.TraceStateString;

        return (traceParent, traceState);
    }

    /// <inheritdoc />
    public async Task SendToSlackAsync(
        string org,
        AltinnEnvironment environment,
        string app,
        DeployEventType eventType,
        string buildId,
        DateTimeOffset? startedDate,
        CancellationToken cancellationToken
    )
    {
        if (
            eventType == DeployEventType.InstallSucceeded
            || eventType == DeployEventType.UpgradeSucceeded
            || eventType == DeployEventType.UninstallSucceeded
        )
        {
            return;
        }

        string status = eventType switch
        {
            DeployEventType.InstallFailed or DeployEventType.UpgradeFailed => "Publisering feilet",
            DeployEventType.UninstallFailed => "Avpublisering feilet",
            _ => eventType.ToString(),
        };

        Uri grafanaUrl = new(GrafanaPodLogsUrl(org, environment, app, startedDate, _timeProvider.GetUtcNow()));
        string buildLogUrl = !string.IsNullOrWhiteSpace(buildId)
            ? $"https://dev.azure.com/brreg/altinn-studio/_build/results?buildId={buildId}&view=logs"
            : null;

        var fields = new List<(string, string)>
        {
            ("Organisasjon", org),
            ("Miljø", environment.Name),
            ("Applikasjon", app),
        };
        if (!_hostEnvironment.IsProduction())
        {
            fields.Add(("Studio-miljø", _hostEnvironment.EnvironmentName));
        }

        var links = new List<(string, string)> { (grafanaUrl.OriginalString, "Grafana") };
        if (buildLogUrl is not null)
        {
            links.Add((buildLogUrl, "Bygglogg"));
        }

        var payload = new NotificationPayload(buildId, status, fields, links, Emoji: "❌");

        await Task.WhenAll(
            _notificationService.NotifyInternalAsync(
                org,
                environment,
                NotificationKind.Deployment,
                payload,
                cancellationToken
            ),
            _notificationService.NotifyServiceOwnersAsync(
                org,
                environment,
                NotificationKind.Deployment,
                payload,
                cancellationToken
            )
        );
    }

    private static string GrafanaPodLogsUrl(
        string org,
        AltinnEnvironment environment,
        string app,
        DateTimeOffset? startedDate,
        DateTimeOffset finishedDate
    )
    {
        var baseDomain = environment.IsProd() ? $"https://{org}.apps.altinn.no" : $"https://{org}.apps.tt02.altinn.no";

        var path = "/monitor/d/ae1906c2hbjeoe/pod-console-error-logs";

        var queryParams = new Dictionary<string, string>
        {
            ["var-rg"] = $"altinnapps-{org}-{(environment.IsProd() ? "prod" : environment.Name)}-rg",
            ["var-PodName"] = $"{org}-{app}-deployment-v2",
        };

        if (startedDate is not null)
        {
            queryParams["from"] = startedDate.Value.ToUnixTimeMilliseconds().ToString();
            queryParams["to"] = finishedDate.ToUnixTimeMilliseconds().ToString();
        }

        return QueryHelpers.AddQueryString($"{baseDomain}{path}", queryParams);
    }
}
