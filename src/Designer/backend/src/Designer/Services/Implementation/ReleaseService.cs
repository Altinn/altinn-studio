#nullable disable
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Net;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Xml;
using Altinn.Platform.Storage.Interface.Enums;
using Altinn.Studio.Designer.Clients.Interfaces;
using Altinn.Studio.Designer.Configuration;
using Altinn.Studio.Designer.Constants;
using Altinn.Studio.Designer.Helpers;
using Altinn.Studio.Designer.Infrastructure.Models;
using Altinn.Studio.Designer.Models;
using Altinn.Studio.Designer.Repository;
using Altinn.Studio.Designer.Repository.Models;
using Altinn.Studio.Designer.Repository.Models.AppScope;
using Altinn.Studio.Designer.Services.Interfaces;
using Altinn.Studio.Designer.Telemetry;
using Altinn.Studio.Designer.TypedHttpClients.AzureDevOps;
using Altinn.Studio.Designer.TypedHttpClients.AzureDevOps.Enums;
using Altinn.Studio.Designer.TypedHttpClients.AzureDevOps.Models;
using Altinn.Studio.Designer.ViewModels.Request;
using Altinn.Studio.Designer.ViewModels.Response;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Microsoft.Rest.TransientFaultHandling;
using NuGet.Versioning;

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
    private readonly IGiteaClient _giteaClient;
    private readonly IApplicationMetadataService _applicationMetadataService;
    private readonly IHttpContextAccessor _httpContextAccessor;
    private readonly GeneralSettings _generalSettings;
    private readonly IApiKeyService _apiKeyService;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<ReleaseService> _logger;

    /// <summary>
    /// Constructor
    /// </summary>
    public ReleaseService(
        IHttpContextAccessor httpContextAccessor,
        IAzureDevOpsBuildClient azureDevOpsBuildClient,
        IReleaseRepository releaseRepository,
        IAppScopesService appScopesService,
        IGiteaClient giteaClient,
        IApplicationMetadataService applicationMetadataService,
        AzureDevOpsSettings azureDevOpsOptions,
        GeneralSettings generalSettings,
        IApiKeyService apiKeyService,
        TimeProvider timeProvider,
        ILogger<ReleaseService> logger
    )
    {
        _azureDevOpsSettings = azureDevOpsOptions;
        _azureDevOpsBuildClient = azureDevOpsBuildClient;
        _releaseRepository = releaseRepository;
        _appScopesService = appScopesService;
        _giteaClient = giteaClient;
        _applicationMetadataService = applicationMetadataService;
        _httpContextAccessor = httpContextAccessor;
        _generalSettings = generalSettings;
        _apiKeyService = apiKeyService;
        _timeProvider = timeProvider;
        _logger = logger;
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
            // The app serves applicationmetadata.json from its image, so the status must be committed before the build.
            // It is committed to the branch being built. The commit stays there if queuing the build fails below.
            // A retry then finds the status in place and makes no new commit. Gitea commits on top of the head of the
            // branch when the update is made, and only checks that this file is unchanged, so a push to another file
            // just before that ends up in the build.
            release.TargetCommitish = await _applicationMetadataService.CommitAppStatusAsync(
                release.Org,
                release.App,
                release.Branch ?? General.DefaultBranch,
                release.TargetCommitish,
                appStatus.Value,
                cancellationToken
            );
            release.AppStatus = appStatus;
        }
        else
        {
            release.AppStatus = await GetCommittedAppStatus(release);
        }

        var (deployToken, authHeaderName) = await GetDeployTokenAsync(httpContext);
        string developer = AuthenticationHelper.GetDeveloperUserName(httpContext);
        AppScopesEntity appScopes = await EnsureDefaultMaskinportenScopesForBuild(
            release,
            developer,
            cancellationToken
        );
        List<string> appMaskinportenScopes = GetMaskinportenScopes(appScopes);
        release.BuildInputs = new ReleaseBuildInputsEntity { MaskinportenScopes = appMaskinportenScopes };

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

    /// <summary>
    /// Reads the status already committed in the built commit. The status on the release is only shown in the release
    /// list, so a failure to read it is logged and does not stop the build.
    /// </summary>
    private async Task<AppStatus?> GetCommittedAppStatus(ReleaseEntity release)
    {
        try
        {
            string appMetadataJson = await _applicationMetadataService.GetApplicationMetadataJsonFromSpecificReference(
                release.Org,
                release.App,
                release.TargetCommitish
            );
            AppStatus? committedAppStatus = ApplicationMetadataJsonHelper.GetStatus(appMetadataJson);
            return committedAppStatus?.IsReleaseStatus() == true ? committedAppStatus : null;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(
                ex,
                "Could not read the app status in commit {CommitId} of {Org}/{App}",
                release.TargetCommitish,
                release.Org,
                release.App
            );
            return null;
        }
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
        string developer,
        CancellationToken cancellationToken
    )
    {
        using var activity = StartActivity(nameof(EnsureDefaultMaskinportenScopesForBuild), release);
        var context = AltinnRepoContext.FromOrgRepo(release.Org, release.App);
        var appScopes = await _appScopesService.GetAppScopesAsync(context, cancellationToken);
        bool hasDefaultScopes = DefaultMaskinportenScopes.ContainsAll(appScopes?.Scopes);
        activity?.SetTag(ServiceTelemetry.Attributes.Release.MaskinportenDefaultScopesPresent, hasDefaultScopes);

        if (!hasDefaultScopes && await ShouldAddDefaultMaskinportenScopes(release, cancellationToken))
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

    private async Task<bool> ShouldAddDefaultMaskinportenScopes(
        ReleaseEntity release,
        CancellationToken cancellationToken
    )
    {
        FileSystemObject appCsproj;
        try
        {
            appCsproj = await _giteaClient.GetFileAsync(
                release.Org,
                release.App,
                "App/App.csproj",
                release.TargetCommitish,
                cancellationToken
            );
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Activity.Current?.SetTag(ServiceTelemetry.Attributes.Release.MaskinportenAppCsprojFetchFailed, true);
            _logger.LogWarning(
                ex,
                "Could not fetch App.csproj while checking default Maskinporten scopes for {Org}/{App} at {TargetCommitish}.",
                release.Org,
                release.App,
                release.TargetCommitish
            );
            return false;
        }

        if (appCsproj?.Content is null)
        {
            return false;
        }

        try
        {
            byte[] csprojContent = Convert.FromBase64String(appCsproj.Content);
            string[] packageNames = ["Altinn.App.Api", "Altinn.App.Api.Experimental"];

            return PackageVersionHelper.TryGetPackageVersionFromCsprojContent(
                    csprojContent,
                    packageNames,
                    out SemanticVersion version
                )
                && version.Major >= 9;
        }
        catch (FormatException ex)
        {
            Activity.Current?.SetTag(ServiceTelemetry.Attributes.Release.MaskinportenAppCsprojDecodeFailed, true);
            _logger.LogWarning(ex, "Could not decode App.csproj content while checking default Maskinporten scopes.");
            return false;
        }
        catch (XmlException ex)
        {
            _logger.LogWarning(ex, "Could not parse App.csproj while checking default Maskinporten scopes.");
            return false;
        }
    }

    private static Activity StartActivity(string methodName, ReleaseEntity release)
    {
        var activity = ServiceTelemetry.Source.StartActivity($"{nameof(ReleaseService)}.{methodName}");
        activity?.SetTag(ServiceTelemetry.Attributes.Release.TargetCommitish, release.TargetCommitish);
        return activity;
    }
}
