using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Altinn.Studio.Designer.Enums;
using Altinn.Studio.Designer.Infrastructure.GitRepository;
using Altinn.Studio.Designer.Models;
using Altinn.Studio.Designer.Models.Checkouts;

namespace Altinn.Studio.Designer.Services.Interfaces.Checkouts;

/// <summary>
/// A developer's checkout of a repository.
/// </summary>
/// <remarks>
/// Each method takes the checkout's lock, so what one request does to a checkout never mixes with what another does,
/// on this server or another. The lock is not reentrant: code that holds an edit must not call the other methods for
/// the same checkout. When the lock is not free within 30 seconds, they throw
/// <see cref="Exceptions.SourceControl.CheckoutBusyException"/>.
/// The methods that take an authenticated context clone the repository when the developer has no checkout of it, and
/// fetch before they answer.
/// </remarks>
public interface IRepoCheckout
{
    /// <summary>
    /// The branch, its uncommitted changes and how it compares with Gitea.
    /// </summary>
    Task<RepoStatus> Status(AltinnAuthenticatedRepoEditingContext repo, CancellationToken cancellationToken = default);

    /// <summary>
    /// The uncommitted changes as patches, by file path.
    /// </summary>
    Task<Dictionary<string, string>> Diff(
        AltinnAuthenticatedRepoEditingContext repo,
        CancellationToken cancellationToken = default
    );

    /// <summary>
    /// The files with uncommitted changes. It asks nothing of Gitea.
    /// </summary>
    Task<List<RepositoryContent>> ChangedFiles(
        AltinnRepoEditingContext repo,
        CancellationToken cancellationToken = default
    );

    /// <summary>
    /// The checked out branch. It asks nothing of Gitea, and takes no lock, since it only reads which branch it is.
    /// </summary>
    CurrentBranchInfo CurrentBranch(AltinnRepoEditingContext repo);

    /// <summary>
    /// Starts a change to the files of the checkout. The lock is held until the edit is disposed, which must be before
    /// other methods are called for the same checkout. Dispose it with <c>await using</c>.
    /// </summary>
    /// <typeparam name="TFiles">
    /// The files to change: <see cref="IAppFiles"/>, <see cref="IDataModelFiles"/>, <see cref="IContentFiles"/>,
    /// <see cref="IResourceFiles"/>, or <see cref="IRepoFiles"/> for any repository.
    /// </typeparam>
    /// <exception cref="Exceptions.SourceControl.RepositoryKindException">
    /// The repository does not have such files.
    /// </exception>
    Task<IRepoEdit<TFiles>> Edit<TFiles>(AltinnRepoEditingContext repo, CancellationToken cancellationToken = default)
        where TFiles : class, IRepoFiles;

    /// <summary>
    /// Brings the changes in Gitea into the checkout.
    /// </summary>
    /// <returns>
    /// The status after pulling. Its <see cref="RepoStatus.RepositoryStatus"/> says whether the pull met conflicts,
    /// which are then in the files, or was stopped by uncommitted changes.
    /// </returns>
    Task<RepoStatus> Pull(AltinnAuthenticatedRepoEditingContext repo, CancellationToken cancellationToken = default);

    /// <summary>
    /// Shares the changes in the checkout: commits them to the checked out branch, together with what others have
    /// pushed to it, and pushes it to Gitea.
    /// </summary>
    Task<ShareResult> Share(
        AltinnAuthenticatedRepoEditingContext repo,
        string? message,
        CancellationToken cancellationToken = default
    );

    /// <summary>
    /// Checks out another branch, unless the checkout has changes that are not shared.
    /// </summary>
    Task<SwitchResult> SwitchBranch(
        AltinnAuthenticatedRepoEditingContext repo,
        string branchName,
        CancellationToken cancellationToken = default
    );

    /// <summary>
    /// Deletes a branch in Gitea and in the checkout.
    /// </summary>
    Task<DeleteBranchResult> DeleteBranch(
        AltinnAuthenticatedRepoEditingContext repo,
        string branchName,
        CancellationToken cancellationToken = default
    );

    /// <summary>
    /// Throws away every change that is not shared, and a pull or share that met conflicts.
    /// </summary>
    /// <returns>The status after discarding.</returns>
    Task<RepoStatus> DiscardChanges(AltinnRepoEditingContext repo, CancellationToken cancellationToken = default);

    /// <summary>
    /// Replaces the checkout with a new clone. Everything that is not in Gitea is lost.
    /// </summary>
    Task Reset(AltinnAuthenticatedRepoEditingContext repo, CancellationToken cancellationToken = default);

    /// <summary>
    /// Replaces the checkout with the files and the history of another repository, to share as this one's.
    /// </summary>
    Task ResetTo(
        AltinnAuthenticatedRepoEditingContext repo,
        AltinnAuthenticatedRepoEditingContext source,
        CancellationToken cancellationToken = default
    );

    /// <summary>
    /// Deletes the checkout, if there is one. The repository in Gitea stays.
    /// </summary>
    Task Delete(AltinnRepoEditingContext repo, CancellationToken cancellationToken = default);
}
