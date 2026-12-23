using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Altinn.Studio.Designer.Enums;
using Altinn.Studio.Designer.Models;
using Altinn.Studio.Designer.Models.Checkouts;
using Altinn.Studio.Designer.Services.Interfaces.Checkouts;
using Altinn.Studio.Designer.Services.Locking;

namespace Altinn.Studio.Designer.Services.Implementation.Checkouts;

/// <summary>
/// Holds the checkout's lock around the git operations of <see cref="CheckoutGit"/>.
/// </summary>
internal sealed class RepoCheckout(CheckoutGit git, ILockService lockService) : IRepoCheckout
{
    /// <inheritdoc/>
    public Task<RepoStatus> Status(
        AltinnAuthenticatedRepoEditingContext repo,
        CancellationToken cancellationToken = default
    ) =>
        Locked(
            repo,
            () =>
            {
                git.EnsureCloned(repo);
                git.Fetch(repo);
                return git.Status(repo);
            },
            cancellationToken
        );

    /// <inheritdoc/>
    public Task<Dictionary<string, string>> Diff(
        AltinnAuthenticatedRepoEditingContext repo,
        CancellationToken cancellationToken = default
    ) =>
        Locked(
            repo,
            () =>
            {
                git.EnsureCloned(repo);
                git.Fetch(repo);
                return git.Diff(repo);
            },
            cancellationToken
        );

    /// <inheritdoc/>
    public Task<List<RepositoryContent>> ChangedFiles(
        AltinnRepoEditingContext repo,
        CancellationToken cancellationToken = default
    ) => Locked(repo, () => git.Status(repo).ContentStatus, cancellationToken);

    /// <inheritdoc/>
    public CurrentBranchInfo CurrentBranch(AltinnRepoEditingContext repo) => git.CurrentBranch(repo);

    /// <inheritdoc/>
    public Task<RepoStatus> Pull(
        AltinnAuthenticatedRepoEditingContext repo,
        CancellationToken cancellationToken = default
    ) =>
        Locked(
            repo,
            () =>
            {
                git.EnsureCloned(repo);
                RepositoryStatus result = git.Pull(repo);
                RepoStatus status = git.Status(repo);
                if (result != RepositoryStatus.Ok)
                {
                    status.RepositoryStatus = result;
                }

                return status;
            },
            cancellationToken
        );

    /// <inheritdoc/>
    public Task<ShareResult> Share(
        AltinnAuthenticatedRepoEditingContext repo,
        string? message,
        CancellationToken cancellationToken = default
    ) => Locked(repo, () => git.Share(repo, message), cancellationToken);

    /// <inheritdoc/>
    public Task<SwitchResult> SwitchBranch(
        AltinnAuthenticatedRepoEditingContext repo,
        string branchName,
        CancellationToken cancellationToken = default
    ) =>
        Locked(
            repo,
            () =>
            {
                git.EnsureCloned(repo);
                return git.SwitchBranch(repo, branchName);
            },
            cancellationToken
        );

    /// <inheritdoc/>
    public Task<DeleteBranchResult> DeleteBranch(
        AltinnAuthenticatedRepoEditingContext repo,
        string branchName,
        CancellationToken cancellationToken = default
    ) =>
        Locked(
            repo,
            () =>
            {
                git.EnsureCloned(repo);
                return git.DeleteBranch(repo, branchName);
            },
            cancellationToken
        );

    /// <inheritdoc/>
    public Task<RepoStatus> DiscardChanges(
        AltinnRepoEditingContext repo,
        CancellationToken cancellationToken = default
    ) =>
        Locked(
            repo,
            () =>
            {
                git.DiscardChanges(repo);
                return git.Status(repo);
            },
            cancellationToken
        );

    /// <inheritdoc/>
    public Task Reset(AltinnAuthenticatedRepoEditingContext repo, CancellationToken cancellationToken = default) =>
        ResetTo(repo, repo, cancellationToken);

    /// <inheritdoc/>
    public Task ResetTo(
        AltinnAuthenticatedRepoEditingContext repo,
        AltinnAuthenticatedRepoEditingContext source,
        CancellationToken cancellationToken = default
    ) => Locked(repo, () => git.Replace(repo, source), cancellationToken);

    /// <inheritdoc/>
    public Task Delete(AltinnRepoEditingContext repo, CancellationToken cancellationToken = default) =>
        Locked(repo, () => git.Delete(repo), cancellationToken);

    private Task Locked(AltinnRepoEditingContext repo, Action action, CancellationToken cancellationToken) =>
        Locked(
            repo,
            () =>
            {
                action();
                return true;
            },
            cancellationToken
        );

    private async Task<T> Locked<T>(AltinnRepoEditingContext repo, Func<T> action, CancellationToken cancellationToken)
    {
        await using IAsyncDisposable _ = await lockService.LockCheckout(repo, LockTimeouts.Request, cancellationToken);
        return action();
    }
}
