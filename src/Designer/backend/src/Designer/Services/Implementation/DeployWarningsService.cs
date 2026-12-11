using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Altinn.Studio.Common.Domain.App;
using Altinn.Studio.Designer.Clients.Interfaces;
using Altinn.Studio.Designer.Helpers.Extensions;
using Altinn.Studio.Designer.Models;
using Altinn.Studio.Designer.Repository;
using Altinn.Studio.Designer.Repository.Models;
using Altinn.Studio.Designer.Services.Interfaces;
using Altinn.Studio.Designer.Services.Models;
using Altinn.Studio.Designer.TypedHttpClients.AzureDevOps.Enums;
using Microsoft.Extensions.Logging;
using NuGet.Versioning;

namespace Altinn.Studio.Designer.Services.Implementation;

/// <summary>
/// Reads the version of the app libraries from the release's record and from the app that runs in the environment,
/// the same source the admin panel uses, and compares them with <see cref="DeployWarnings.For"/>.
/// </summary>
public sealed class DeployWarningsService(
    IReleaseRepository releaseRepository,
    IGiteaClient giteaClient,
    IAppResourcesService appResourcesService,
    IEnvironmentsService environmentsService,
    AppContract contract,
    TimeProvider timeProvider,
    ILogger<DeployWarningsService> logger
) : IDeployWarningsService
{
    private const string ProductionEnvironmentType = "production";
    private const string AppProjectPath = "App/App.csproj";

    // The deploy confirmation waits for the warnings, so the reads from other services share one deadline. An app that
    // is down would otherwise hold it for the whole timeout of the HTTP client.
    private static readonly TimeSpan s_timeout = TimeSpan.FromSeconds(5);

    /// <inheritdoc />
    public async Task<DeployWarnings?> Get(
        string org,
        string app,
        string tagName,
        string envName,
        CancellationToken cancellationToken
    )
    {
        using var timeout = new CancellationTokenSource(s_timeout, timeProvider);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeout.Token);
        ReleaseEntity? release = (
            await releaseRepository.Get(
                org,
                app,
                tagName,
                null,
                [BuildResult.Succeeded.ToEnumMemberAttributeValue()],
                cancellationToken
            )
        ).FirstOrDefault();
        EnvironmentModel? environment = (await GetEnvironments(deadline.Token, cancellationToken)).FirstOrDefault(
            item => item.Name == envName
        );
        if (release is null || environment is null)
        {
            return null;
        }

        Task<SemanticVersion?> releaseVersion = GetReleaseAppLibVersion(
            org,
            app,
            release,
            deadline.Token,
            cancellationToken
        );
        Task<SemanticVersion?> environmentVersion = GetEnvironmentAppLibVersion(
            org,
            app,
            envName,
            deadline.Token,
            cancellationToken
        );
        await Task.WhenAll(releaseVersion, environmentVersion);

        bool toProduction = string.Equals(
            environment.Type,
            ProductionEnvironmentType,
            StringComparison.OrdinalIgnoreCase
        );
        return DeployWarnings.For(await releaseVersion, await environmentVersion, toProduction);
    }

    // Without the environments there is nothing to compare with, so not reading them in time fails the check.
    private async Task<List<EnvironmentModel>> GetEnvironments(
        CancellationToken deadline,
        CancellationToken cancellationToken
    )
    {
        try
        {
            return await environmentsService.GetEnvironments(deadline);
        }
        catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException($"The environments were not read within {s_timeout}.", ex);
        }
    }

    // Designer records the version of the app libraries when it accepts a release. A release from before that has no
    // record, so its version is read as accepting would read it from App/App.csproj alone, at the commit the release
    // names. A version that a condition, another file or a central package version decides is then unknown (issue
    // #20309), and so is the version of a release that names a branch, which may have moved since the release built.
    private async Task<SemanticVersion?> GetReleaseAppLibVersion(
        string org,
        string app,
        ReleaseEntity release,
        CancellationToken deadline,
        CancellationToken cancellationToken
    )
    {
        if (release.BuildInputs?.ReleaseRecord is { } record)
        {
            return
                record.TryGetValue(contract.ImageLabels.FormsAppLibraryVersion, out string? recorded)
                && SemanticVersion.TryParse(recorded, out SemanticVersion? version)
                ? version
                : null;
        }

        if (!CommitSha.TryParse(release.TargetCommitish, out CommitSha commit))
        {
            return null;
        }

        FileSystemObject? appProject;
        try
        {
            appProject = await giteaClient.GetFileAsync(org, app, AppProjectPath, commit.Value, deadline);
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning(
                ex,
                "Could not fetch App.csproj for deploy warnings for {Org}/{App} at {Commit}.",
                org.WithoutLineBreaks(),
                app.WithoutLineBreaks(),
                commit.Value
            );
            return null;
        }

        if (appProject?.Content is null || !TryDecode(appProject.Content, out byte[]? content))
        {
            return null;
        }

        var reader = new AppDescriptionReader();
        reader.Read(ProjectFiles.AppProject, content);
        return
            reader.Build().AcceptRelease(contract) is ReleaseDecision.Accepted { Release.LibraryVersion: { } library }
            && SemanticVersion.TryParse(library.Value, out SemanticVersion? accepted)
            ? accepted
            : null;
    }

    private static bool TryDecode(string base64, [NotNullWhen(true)] out byte[]? content)
    {
        try
        {
            content = Convert.FromBase64String(base64);
            return true;
        }
        catch (FormatException)
        {
            content = null;
            return false;
        }
    }

    private async Task<SemanticVersion?> GetEnvironmentAppLibVersion(
        string org,
        string app,
        string envName,
        CancellationToken deadline,
        CancellationToken cancellationToken
    )
    {
        try
        {
            var applicationMetadata = await appResourcesService.GetApplicationMetadata(org, envName, app, deadline);
            return NuGetVersion.TryParse(applicationMetadata?.AltinnNugetVersion, out NuGetVersion? version)
                ? version
                : null;
        }
        catch (Exception) when (!cancellationToken.IsCancellationRequested)
        {
            // Such as an app that does not run in the environment, or does not answer.
            return null;
        }
    }

    private sealed class ProjectFiles : AppSource
    {
        public static AppFilePath AppProject { get; } =
            TryCreatePath(AppProjectPath, out AppFilePath? path)
                ? path
                : throw new InvalidOperationException($"{AppProjectPath} is not a path in an app.");
    }
}
