using System.IO;
using System.Linq;
using Altinn.Studio.Designer.Constants;
using Altinn.Studio.Designer.Exceptions.SourceControl;
using Altinn.Studio.Designer.Infrastructure.GitRepository;
using Altinn.Studio.Designer.Models;
using Altinn.Studio.Designer.Services.Implementation.Checkouts;
using Altinn.Studio.Designer.Services.Interfaces.GitOps;
using LibGit2Sharp;
using GitRepository = LibGit2Sharp.Repository;

namespace Altinn.Studio.Designer.Services.Implementation.GitOps;

internal sealed class GitOpsClone(GitRemote remote) : IGitOpsClone
{
    /// <inheritdoc/>
    public void Clone(AltinnAuthenticatedRepoEditingContext repo, string path) => remote.Clone(repo, path);

    /// <inheritdoc/>
    public void ResetToRemote(AltinnAuthenticatedRepoEditingContext repo, string path) =>
        GitTelemetry.Trace(
            "git.reset_to_remote",
            repo,
            _ =>
            {
                using GitRepository git = new(path);
                LibGit2Configuration.AssertSymbolicLinksDisabled(git.Config);
                // A clone made against another server would otherwise fetch from it and push its history here.
                remote.PointOriginAt(git, repo);
                // Without pruning, a branch the remote deleted is still found and would be pushed again.
                remote.Fetch(git, repo, prune: true);
                Commit remoteTip =
                    GitRemote.BranchOnOrigin(git, General.DefaultBranch)?.Tip
                    ?? throw new BranchNotFoundException($"Remote branch 'origin/{General.DefaultBranch}' not found.");

                Branch branch =
                    git.Branches[General.DefaultBranch] ?? git.CreateBranch(General.DefaultBranch, remoteTip);
                Commands.Checkout(
                    git,
                    GitRemote.TrackOrigin(git, branch),
                    new CheckoutOptions { CheckoutModifiers = CheckoutModifiers.Force }
                );
                git.Reset(ResetMode.Hard, remoteTip);
                RemoveUntrackedAndIgnoredFiles(git);
            }
        );

    /// <inheritdoc/>
    public void CommitAndPush(AltinnAuthenticatedRepoEditingContext repo, string path, string message) =>
        GitTelemetry.Trace(
            "git.commit_and_push",
            repo,
            _ =>
            {
                using GitRepository git = new(path);
                remote.CommitAllAndPush(git, repo, General.DefaultBranch, message);
            }
        );

    /// <summary>
    /// Leaves only the tracked files, as a fresh clone has. RemoveUntrackedFiles keeps ignored files, and when it
    /// removes the untracked .gitignore that ignored them, a later commit of all changes would include them.
    /// </summary>
    /// <exception cref="IOException">An entry cannot be found under its name, so it cannot be removed.</exception>
    private static void RemoveUntrackedAndIgnoredFiles(GitRepository git)
    {
        // Without recursion, libgit2 leaves out ignored files in an ignored folder that also holds tracked files.
        // It still lists a nested repository as one entry.
        RepositoryStatus status = git.RetrieveStatus(
            new StatusOptions { RecurseIgnoredDirs = true, RecurseUntrackedDirs = true }
        );
        foreach (StatusEntry entry in status.Untracked.Concat(status.Ignored))
        {
            string path = Path.Join(git.Info.WorkingDirectory, entry.FilePath);
            if (Directory.Exists(path))
            {
                Directory.Delete(path, true);
            }
            else if (File.Exists(path))
            {
                File.Delete(path);
            }
            else
            {
                // Such as a name that is not valid UTF-8. Staging all changes would fail on it later.
                throw new IOException($"Could not remove '{entry.FilePath}' from the working directory.");
            }
        }
    }
}
