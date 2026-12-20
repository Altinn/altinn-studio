using System.Threading.Tasks;
using Altinn.Studio.Designer.Enums;
using Altinn.Studio.Designer.Models;

namespace Altinn.Studio.Designer.Services.Interfaces;

public interface IBranchService
{
    DeleteBranchResult DeleteBranch(AltinnAuthenticatedRepoEditingContext authenticatedContext, string branchName);

    /// <summary>
    /// Puts the local commits of the checked-out branch on top of the remote branch and pushes it, after a push was
    /// refused because someone else pushed first. Tells the developer's open Designer which files changed.
    /// </summary>
    /// <exception cref="LibGit2Sharp.NonFastForwardException">The local and remote changes conflict.</exception>
    Task CombineWithRemoteAndPublish(AltinnAuthenticatedRepoEditingContext authenticatedContext, string branchName);
}
