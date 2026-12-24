using System;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Altinn.Studio.Designer.Constants;
using Altinn.Studio.Designer.Factories;
using Altinn.Studio.Designer.Infrastructure.GitRepository;
using Altinn.Studio.Designer.Models;
using Altinn.Studio.Designer.Services.Implementation.Checkouts;
using Altinn.Studio.Designer.Services.Interfaces.Organisation;
using Altinn.Studio.Designer.Services.Locking;
using Altinn.Studio.Designer.Telemetry;
using LibGit2Sharp;
using GitRepository = LibGit2Sharp.Repository;
using RepositoryStatus = Altinn.Studio.Designer.Enums.RepositoryStatus;

namespace Altinn.Studio.Designer.Services.Implementation.Organisation;

internal sealed class OrgLibraryPublisher(
    CheckoutGit checkouts,
    GitRemote remote,
    ILockService lockService,
    AltinnGitRepositoryFactory files
) : IOrgLibraryPublisher
{
    /// <inheritdoc/>
    public async Task Publish(
        AltinnAuthenticatedRepoEditingContext repo,
        string? baseCommitSha,
        string message,
        Func<IRepoFiles, CancellationToken, Task> writeFiles,
        CancellationToken cancellationToken = default
    )
    {
        await using IAsyncDisposable _ = await lockService.LockCheckout(repo, LockTimeouts.Request, cancellationToken);
        checkouts.EnsureCloned(repo);
        using GitRepository git = checkouts.Open(repo);
        CheckoutGit.CheckOut(git, General.DefaultBranch);
        RepositoryStatus pulled = checkouts.Pull(git, repo);
        if (pulled != RepositoryStatus.Ok)
        {
            // Committing now would build on an outdated clone, or commit conflict markers.
            throw new NonFastForwardException($"Could not update {repo.Org}/{repo.Repo} from Gitea: {pulled}.");
        }

        if (GitRemote.BranchOnOrigin(git, General.DefaultBranch)?.Tip.Sha == baseCommitSha)
        {
            await writeFiles(files.Open(repo), cancellationToken);
            CommitChanges(git, repo, message);
        }
        else
        {
            await CommitOnTopOfOthers(git, repo, baseCommitSha, message, writeFiles, cancellationToken);
        }

        remote.Push(git, repo, General.DefaultBranch);
    }

    /// <summary>
    /// Commits in a branch from the commit the developer saw, and moves that commit on top of the default branch.
    /// </summary>
    private async Task CommitOnTopOfOthers(
        GitRepository git,
        AltinnAuthenticatedRepoEditingContext repo,
        string? baseCommitSha,
        string message,
        Func<IRepoFiles, CancellationToken, Task> writeFiles,
        CancellationToken cancellationToken
    )
    {
        string branchName = ConflictBranchName(repo.Developer);
        // From an earlier conflict.
        if (CheckoutGit.LocalBranch(git, branchName) is not null)
        {
            git.Branches.Remove(branchName);
        }

        remote.DeleteBranch(git, repo, branchName);
        Commit baseCommit = baseCommitSha is null
            ? git.Head.Tip
            : git.Lookup<Commit>(baseCommitSha)
                ?? throw new ArgumentException(
                    $"Commit '{baseCommitSha}' not found in repository.",
                    nameof(baseCommitSha)
                );
        git.CreateBranch(branchName, baseCommit);
        CheckoutGit.CheckOut(git, branchName);
        await writeFiles(files.Open(repo), cancellationToken);
        CommitChanges(git, repo, message);
        if (!TryRebaseOntoDefaultBranch(git, repo))
        {
            remote.Push(git, repo, branchName);
            throw new NonFastForwardException(
                $"The changes conflict with the latest ones in {repo.Org}/{repo.Repo}. They are in branch '{branchName}'."
            );
        }

        CheckoutGit.CheckOut(git, General.DefaultBranch);
        // The branch is ahead of the default one after the rebase, so this fast-forwards.
        git.Merge(git.Branches[branchName], GitCommits.SignatureOf(repo.Developer));
        git.Branches.Remove(branchName);
    }

    private static bool TryRebaseOntoDefaultBranch(GitRepository git, AltinnAuthenticatedRepoEditingContext repo) =>
        GitTelemetry.Trace(
            "git.rebase",
            repo,
            activity =>
            {
                LibGit2Configuration.AssertSymbolicLinksDisabled(git.Config);
                RebaseResult result = git.Rebase.Start(
                    git.Head,
                    git.Branches[General.DefaultBranch],
                    null,
                    GitCommits.IdentityOf(repo.Developer),
                    new RebaseOptions { FileConflictStrategy = CheckoutFileConflictStrategy.Ours }
                );
                activity?.SetTag(ServiceTelemetry.Attributes.Git.RebaseStatus, result.Status.ToString());
                if (result.Status == RebaseStatus.Complete)
                {
                    return true;
                }

                git.Rebase.Abort();
                activity.SetError("rebase_conflicts");
                return false;
            }
        );

    private static void CommitChanges(GitRepository git, AltinnAuthenticatedRepoEditingContext repo, string message)
    {
        if (git.RetrieveStatus().IsDirty)
        {
            GitCommits.CommitAll(git, repo.Developer, message);
        }
    }

    internal static string ConflictBranchName(string developer)
    {
        byte[] hash = MD5.HashData(Encoding.UTF8.GetBytes(developer));
        return $"{developer}-{Convert.ToHexString(hash)[..5]}-MergeConflict";
    }
}
