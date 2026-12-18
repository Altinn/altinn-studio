#nullable disable
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Net;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Altinn.Platform.Storage.Interface.Enums;
using Altinn.Studio.Common.Domain.App;
using Altinn.Studio.Designer.Configuration;
using Altinn.Studio.Designer.Constants;
using Altinn.Studio.Designer.Filters.Deployments;
using Altinn.Studio.Designer.Helpers;
using Altinn.Studio.Designer.Infrastructure.Models;
using Altinn.Studio.Designer.Models;
using Altinn.Studio.Designer.Repository;
using Altinn.Studio.Designer.Repository.Models;
using Altinn.Studio.Designer.Repository.Models.AppScope;
using Altinn.Studio.Designer.Services.Interfaces;
using Altinn.Studio.Designer.Services.Models;
using Altinn.Studio.Designer.Telemetry;
using Altinn.Studio.Designer.TypedHttpClients.AzureDevOps;
using Altinn.Studio.Designer.TypedHttpClients.AzureDevOps.Enums;
using Altinn.Studio.Designer.TypedHttpClients.AzureDevOps.Models;
using Altinn.Studio.Designer.ViewModels.Request;
using Altinn.Studio.Designer.ViewModels.Response;
using Microsoft.AspNetCore.Http;
using Microsoft.Rest.TransientFaultHandling;

namespace Altinn.Studio.Designer.Services.Implementation;

/// <summary>
/// The business logic service for release
/// </summary>
public class ReleaseService : IReleaseService
{
    private readonly IAzureDevOpsBuildClient _azureDevOpsBuildClient;
    private readonly AzureDevOpsSettings _azureDevOpsSettings;
    private readonly IReleaseRepository _releaseRepository;
    private readonly IAppScopesService _appScopesService;
    private readonly IReleaseAcceptor _releaseAcceptor;
    private readonly AppContract _contract;
    private readonly IApplicationMetadataService _applicationMetadataService;
    private readonly IHttpContextAccessor _httpContextAccessor;
    private readonly GeneralSettings _generalSettings;
    private readonly IApiKeyService _apiKeyService;
    private readonly TimeProvider _timeProvider;

    /// <summary>
    /// Constructor
    /// </summary>
    public ReleaseService(
        IHttpContextAccessor httpContextAccessor,
        IAzureDevOpsBuildClient azureDevOpsBuildClient,
        IReleaseRepository releaseRepository,
        IAppScopesService appScopesService,
        IReleaseAcceptor releaseAcceptor,
        AppContract contract,
        IApplicationMetadataService applicationMetadataService,
        AzureDevOpsSettings azureDevOpsOptions,
        GeneralSettings generalSettings,
        IApiKeyService apiKeyService,
        TimeProvider timeProvider
    )
    {
        _azureDevOpsSettings = azureDevOpsOptions;
        _azureDevOpsBuildClient = azureDevOpsBuildClient;
        _releaseRepository = releaseRepository;
        _appScopesService = appScopesService;
        _releaseAcceptor = releaseAcceptor;
        _contract = contract;
        _applicationMetadataService = applicationMetadataService;
        _httpContextAccessor = httpContextAccessor;
        _generalSettings = generalSettings;
        _apiKeyService = apiKeyService;
        _timeProvider = timeProvider;
    }

    /// <inheritdoc/>
    public async Task<ReleaseEntity> CreateAsync(ReleaseEntity release, AppStatus? appStatus = null)
    {
        var httpContext = _httpContextAccessor.HttpContext;
        var cancellationToken = httpContext.RequestAborted;
        cancellationToken.ThrowIfCancellationRequested();
        release.PopulateBaseProperties(release.Org, release.App, httpContext);

        await ValidateUniquenessOfRelease(release, cancellationToken);

        if (appStatus is not null)
        {
            // The app serves applicationmetadata.json from its image, so the status is committed, to the branch being
            // built, before the commit is accepted and built. The commit stays there if accepting it or queuing the
            // build fails below. A retry then finds the status in place and makes no new commit. Gitea commits on top
            // of the head of the branch when the update is made, and only checks that this file is unchanged, so a push
            // to another file just before that ends up in the build.
            release.TargetCommitish = await _applicationMetadataService.CommitAppStatusAsync(
                release.Org,
                release.App,
                release.Branch ?? General.DefaultBranch,
                release.TargetCommitish,
                appStatus.Value,
                cancellationToken
            );
        }

        // The release and its build are of the commit the target names now, also when it names a branch.
        AcceptedCommit acceptedCommit = await _releaseAcceptor.Accept(
            release.Org,
            release.App,
            release.TargetCommitish,
            cancellationToken
        );
        release.TargetCommitish = acceptedCommit.Commit;
        release.AppStatus = appStatus ?? await GetCommittedAppStatus(release);
        AcceptedRelease accepted = acceptedCommit.Release;
        IReadOnlyDictionary<string, string> record = accepted.Record();

        var (deployToken, authHeaderName) = await GetDeployTokenAsync(httpContext);
        string developer = AuthenticationHelper.GetDeveloperUserName(httpContext);
        AppScopesEntity appScopes = await EnsureDefaultMaskinportenScopesForBuild(
            release,
            accepted,
            developer,
            cancellationToken
        );
        List<string> appMaskinportenScopes = GetMaskinportenScopes(appScopes);
        release.BuildInputs = new ReleaseBuildInputsEntity
        {
            MaskinportenScopes = appMaskinportenScopes,
            ReleaseRecord = new Dictionary<string, string>(record),
        };

        QueueBuildParameters queueBuildParameters = new()
        {
            AppCommitId = release.TargetCommitish,
            AppOwner = release.Org,
            AppRepo = release.App,
            TagName = release.TagName,
            GiteaEnvironment = $"{_generalSettings.HostName}/repos",
            AppDeployToken = deployToken,
            AppAuthHeaderName = authHeaderName,
            AltinnStudioHostname = _generalSettings.HostName,
            AppMaskinportenScopes = SerializeAppScopes(appMaskinportenScopes),
            AppRuntimeVersion = Label(record, _contract.ImageLabels.RuntimeVersion),
            AppFormsAppLibraryVersion = Label(record, _contract.ImageLabels.FormsAppLibraryVersion),
            AppSpec = Label(record, _contract.ImageLabels.AppSpec),
            AppFormsAppBaseImageLine = accepted
                is AcceptedRelease.OnRuntimeVersion { Dockerfile: ReleaseDockerfile.FormsAppDefault dockerfile }
                ? dockerfile.Line.Name
                : string.Empty,
        };

        // NOTE: these codepaths are sensitive to leaving partial state/progress if the user/caller
        // cancels the request, but we prefer to atleast attempt the completion once we've started mutating some state
        // This particular multi-step process starts mutating state by queuing the ADO build
        cancellationToken = CancellationToken.None;
        Build queuedBuild = await _azureDevOpsBuildClient.QueueAsync(
            queueBuildParameters,
            _azureDevOpsSettings.BuildDefinitionId,
            cancellationToken
        );

        release.Build = new BuildEntity
        {
            Id = queuedBuild.Id.ToString(),
            Status = queuedBuild.Status,
            Result = BuildResult.None,
            Started = queuedBuild.StartTime,
        };

        return await _releaseRepository.Create(release);
    }

    /// <inheritdoc/>
    public async Task<SearchResults<ReleaseEntity>> GetAsync(string org, string app, DocumentQueryModel query)
    {
        IEnumerable<ReleaseEntity> results = await _releaseRepository.Get(org, app, query);
        return new SearchResults<ReleaseEntity> { Results = results };
    }

    /// <inheritdoc/>
    public async Task UpdateAsync(string buildNumber, string appOwner)
    {
        IEnumerable<ReleaseEntity> releaseDocuments = await _releaseRepository.Get(appOwner, buildNumber);
        ReleaseEntity releaseEntity = releaseDocuments.Single();

        BuildEntity buildEntity = await _azureDevOpsBuildClient.Get(buildNumber, CancellationToken.None);
        ReleaseEntity release = new() { Build = buildEntity };

        releaseEntity.Build.Status = release.Build.Status;
        releaseEntity.Build.Result = release.Build.Result;
        releaseEntity.Build.Started = release.Build.Started;
        releaseEntity.Build.Finished = release.Build.Finished;

        await _releaseRepository.Update(releaseEntity);
    }

    // Deploys read the same file and fail the same way, so a build that cannot read it would not deploy either.
    // A missing status is allowed, so that workflows from before app statuses keep building.
    private async Task<AppStatus?> GetCommittedAppStatus(ReleaseEntity release)
    {
        string appMetadataJson = await _applicationMetadataService.GetApplicationMetadataJsonFromSpecificReference(
            release.Org,
            release.App,
            release.TargetCommitish
        );
        if (
            ApplicationMetadataJsonHelper.TryGetStatus(appMetadataJson, out AppStatus? status, out string value)
            && status?.IsReleaseStatus() != false
        )
        {
            return status;
        }

        throw new ReleaseRefusedException(
            ReleaseErrorCodes.AppStatusInvalid,
            [
                ReleaseProblem.InvalidAppStatus(
                    ApplicationMetadataService.ApplicationMetadataFilePath,
                    value,
                    AppStatusExtensions.ReleaseStatuses.Select(s => s.ToString())
                ),
            ]
        );
    }

    private async Task ValidateUniquenessOfRelease(ReleaseEntity release, CancellationToken _)
    {
        List<string> buildStatus = new()
        {
            BuildStatus.InProgress.ToEnumMemberAttributeValue(),
            BuildStatus.NotStarted.ToEnumMemberAttributeValue(),
        };

        List<string> buildResult = new() { BuildResult.Succeeded.ToEnumMemberAttributeValue() };

        IEnumerable<ReleaseEntity> existingReleaseEntity = await _releaseRepository.Get(
            release.Org,
            release.App,
            release.TagName,
            buildStatus,
            buildResult
        );
        if (existingReleaseEntity.Any())
        {
            throw new HttpRequestWithStatusException("A release with the same properties already exist.")
            {
                StatusCode = HttpStatusCode.Conflict,
            };
        }
    }

    private async Task<(string Token, string AuthHeaderName)> GetDeployTokenAsync(HttpContext httpContext)
    {
        string username = AuthenticationHelper.GetDeveloperUserName(httpContext);
        var (rawKey, _) = await _apiKeyService.CreateAsync(
            username,
            $"release-{Guid.NewGuid()}",
            Altinn.Studio.Designer.Models.ApiKey.ApiKeyType.System,
            _timeProvider.GetUtcNow().AddHours(1)
        );
        return (rawKey, "X-Api-Key");
    }

    private async Task<AppScopesEntity> EnsureDefaultMaskinportenScopesForBuild(
        ReleaseEntity release,
        AcceptedRelease accepted,
        string developer,
        CancellationToken cancellationToken
    )
    {
        using var activity = StartActivity(nameof(EnsureDefaultMaskinportenScopesForBuild), release);
        var context = AltinnRepoContext.FromOrgRepo(release.Org, release.App);
        var appScopes = await _appScopesService.GetAppScopesAsync(context, cancellationToken);
        bool hasDefaultScopes = DefaultMaskinportenScopes.ContainsAll(appScopes?.Scopes);
        activity?.SetTag(ServiceTelemetry.Attributes.Release.MaskinportenDefaultScopesPresent, hasDefaultScopes);

        if (!hasDefaultScopes && accepted.LibraryVersion is { Major: >= 9 })
        {
            appScopes = await _appScopesService.AddDefaultMaskinportenScopesAsync(
                AltinnRepoEditingContext.FromOrgRepoDeveloper(release.Org, release.App, developer),
                cancellationToken
            );
            activity?.SetTag(ServiceTelemetry.Attributes.Release.MaskinportenDefaultScopesAdded, true);
        }
        else
        {
            activity?.SetTag(ServiceTelemetry.Attributes.Release.MaskinportenDefaultScopesAdded, false);
        }

        return appScopes;
    }

    private static List<string> GetMaskinportenScopes(AppScopesEntity appScopes)
    {
        return appScopes
                ?.Scopes.Select(s => s.Scope)
                .Distinct(StringComparer.Ordinal)
                .OrderBy(scope => scope, StringComparer.Ordinal)
                .ToList()
            ?? new List<string>();
    }

    private static string SerializeAppScopes(List<string> scopes) => JsonSerializer.Serialize(scopes);

    // The build leaves out a label whose value is empty.
    private static string Label(IReadOnlyDictionary<string, string> record, string name) =>
        record.TryGetValue(name, out string value) ? value : string.Empty;

    private static Activity StartActivity(string methodName, ReleaseEntity release)
    {
        var activity = ServiceTelemetry.Source.StartActivity($"{nameof(ReleaseService)}.{methodName}");
        activity?.SetTag(ServiceTelemetry.Attributes.Release.TargetCommitish, release.TargetCommitish);
        return activity;
    }
}
