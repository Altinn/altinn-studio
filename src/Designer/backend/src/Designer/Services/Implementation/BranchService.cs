using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using Altinn.Studio.Designer.Constants;
using Altinn.Studio.Designer.Enums;
using Altinn.Studio.Designer.Helpers;
using Altinn.Studio.Designer.Hubs.Sync;
using Altinn.Studio.Designer.Models;
using Altinn.Studio.Designer.Services.Interfaces;
using Microsoft.AspNetCore.SignalR;

namespace Altinn.Studio.Designer.Services.Implementation;

public class BranchService(ISourceControl sourceControl, IHubContext<SyncHub, ISyncClient> syncHub) : IBranchService
{
    private const int MaxPublishAttempts = 3;

    private readonly ISourceControl _sourceControl = sourceControl;
    private readonly IHubContext<SyncHub, ISyncClient> _syncHub = syncHub;

    public DeleteBranchResult DeleteBranch(
        AltinnAuthenticatedRepoEditingContext authenticatedContext,
        string branchName
    )
    {
        if (string.IsNullOrWhiteSpace(branchName))
        {
            return DeleteBranchResult.InvalidBranchName;
        }

        try
        {
            Guard.AssertValidRepoBranchName(branchName);
        }
        catch (ArgumentException)
        {
            return DeleteBranchResult.InvalidBranchName;
        }

        if (branchName == General.DefaultBranch)
        {
            return DeleteBranchResult.DefaultBranchProtected;
        }

        AltinnRepoEditingContext editingContext = authenticatedContext.RepoEditingContext;
        CurrentBranchInfo currentBranch = _sourceControl.GetCurrentBranch(editingContext);
        if (currentBranch.BranchName == branchName)
        {
            return DeleteBranchResult.CheckedOutBranchProtected;
        }

        _sourceControl.DeleteRemoteBranchIfExists(authenticatedContext, branchName);
        _sourceControl.DeleteLocalBranchIfExists(editingContext, branchName);

        return DeleteBranchResult.Success;
    }

    public async Task CombineWithRemoteAndPublish(
        AltinnAuthenticatedRepoEditingContext authenticatedContext,
        string branchName
    )
    {
        // Combining puts the local commits on top of the remote ones and keeps the history linear, where pulling would
        // add a merge commit.
        List<RepositoryContent> changedFiles = [];
        for (int attempt = 1; ; attempt++)
        {
            CombineResult combineResult = _sourceControl.CombineWithRemoteBranch(authenticatedContext, branchName);
            if (combineResult.HasConflicts)
            {
                throw new LibGit2Sharp.NonFastForwardException(
                    $"Combining with remote branch '{branchName}' met conflicts."
                );
            }

            changedFiles.AddRange(combineResult.ContentStatus);
            try
            {
                _sourceControl.PublishBranch(authenticatedContext, branchName);
                break;
            }
            catch (LibGit2Sharp.NonFastForwardException) when (attempt < MaxPublishAttempts)
            {
                // Someone pushed again while this combined.
            }
        }

        foreach (RepositoryContent repoContent in changedFiles)
        {
            Source source = new(Path.GetFileName(repoContent.FilePath), repoContent.FilePath);
            await _syncHub.Clients.Group(authenticatedContext.Developer).FileSyncSuccess(new SyncSuccess(source));
        }
    }
}
