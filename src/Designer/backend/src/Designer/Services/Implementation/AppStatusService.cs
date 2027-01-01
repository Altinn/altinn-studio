using System.Threading;
using System.Threading.Tasks;
using Altinn.Platform.Storage.Interface.Enums;
using Altinn.Studio.Designer.Exceptions.SourceControl;
using Altinn.Studio.Designer.Helpers;
using Altinn.Studio.Designer.Infrastructure.GitRepository;
using Altinn.Studio.Designer.Models;
using Altinn.Studio.Designer.Models.Dto;
using Altinn.Studio.Designer.Services.Interfaces;
using Altinn.Studio.Designer.TypedHttpClients.Exceptions;
using LibGit2Sharp;

namespace Altinn.Studio.Designer.Services.Implementation;

public class AppStatusService(
    ISourceControl sourceControl,
    IBranchService branchService,
    IApplicationMetadataService applicationMetadataService,
    IAltinnGitRepositoryFactory altinnGitRepositoryFactory
) : IAppStatusService
{
    private const string ApplicationMetadataFilePath = "App/config/applicationmetadata.json";

    /// <inheritdoc />
    public async Task<AppStatus?> GetCommittedAppStatus(AltinnRepoEditingContext editingContext)
    {
        string branchName = sourceControl.GetCurrentBranch(editingContext).BranchName;
        try
        {
            string appMetadataJson = await applicationMetadataService.GetApplicationMetadataJsonFromSpecificReference(
                editingContext.Org,
                editingContext.Repo,
                branchName
            );
            return ApplicationMetadataJsonHelper.GetStatus(appMetadataJson);
        }
        catch (NotFoundHttpRequestException)
        {
            // The branch is not pushed yet, or has no applicationmetadata.json
            return null;
        }
    }

    /// <inheritdoc />
    public async Task SetAppStatus(
        AltinnAuthenticatedRepoEditingContext authenticatedContext,
        AppStatus status,
        OtherAppMetadataChanges? otherChanges,
        CancellationToken cancellationToken = default
    )
    {
        AltinnAppGitRepository appRepository = altinnGitRepositoryFactory.GetAltinnAppGitRepository(
            authenticatedContext.Org,
            authenticatedContext.Repo,
            authenticatedContext.Developer
        );
        string workingJson = await appRepository.ReadTextByRelativePathAsync(
            ApplicationMetadataFilePath,
            cancellationToken
        );
        string? committedJson = sourceControl.GetCommittedFileContent(
            authenticatedContext.RepoEditingContext,
            ApplicationMetadataFilePath
        );
        bool hasOtherChanges =
            committedJson is not null && !ApplicationMetadataJsonHelper.EqualExceptStatus(committedJson, workingJson);
        if (hasOtherChanges && otherChanges is null)
        {
            throw new OtherAppMetadataChangesException();
        }

        string baseJson =
            hasOtherChanges && otherChanges == OtherAppMetadataChanges.Discard ? committedJson! : workingJson;
        string updatedJson = ApplicationMetadataJsonHelper.SetStatusInRepositoryFile(baseJson, status);
        if (updatedJson != workingJson)
        {
            await appRepository.WriteTextByRelativePathAsync(
                ApplicationMetadataFilePath,
                updatedJson,
                cancellationToken: cancellationToken
            );
        }

        string branchName = sourceControl.GetCurrentBranch(authenticatedContext.RepoEditingContext).BranchName;
        try
        {
            sourceControl.CommitAndPushFile(
                authenticatedContext,
                branchName,
                ApplicationMetadataFilePath,
                $"Set app status to {status}"
            );
        }
        catch (NonFastForwardException)
        {
            await branchService.CombineWithRemoteAndPublish(authenticatedContext, branchName);
        }
    }
}
