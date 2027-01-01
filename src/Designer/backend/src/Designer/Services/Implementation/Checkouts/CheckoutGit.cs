using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Altinn.Studio.Common.Domain;
using Altinn.Studio.Designer.Configuration;
using Altinn.Studio.Designer.Constants;
using Altinn.Studio.Designer.Enums;
using Altinn.Studio.Designer.Exceptions.SourceControl;
using Altinn.Studio.Designer.Helpers;
using Altinn.Studio.Designer.Infrastructure.GitRepository;
using Altinn.Studio.Designer.Models;
using Altinn.Studio.Designer.Models.Checkouts;
using Altinn.Studio.Designer.Services.Implementation.Assistant;
using Altinn.Studio.Designer.Telemetry;
using LibGit2Sharp;
using Microsoft.Extensions.Logging;
using FileStatus = LibGit2Sharp.FileStatus;
using GitRepository = LibGit2Sharp.Repository;
using RepositoryStatus = Altinn.Studio.Designer.Enums.RepositoryStatus;

namespace Altinn.Studio.Designer.Services.Implementation.Checkouts;

/// <summary>
/// The git operations on a developer's checkout. It takes no lock, so its callers must hold the checkout's.
/// <see cref="RepoCheckout"/> is the way to it for the rest of Designer.
/// </summary>
internal sealed class CheckoutGit(
    ServiceRepositorySettings repositorySettings,
    GitRemote remote,
    ILogger<CheckoutGit> logger
)
{
    // Someone may push again while Studio combines.
    private const int MaxPushAttempts = 3;

    /// <summary>
    /// The folder of the checkout, whether it exists or not.
    /// </summary>
    public string PathOf(AltinnRepoEditingContext repo) =>
        repositorySettings.GetServicePath(repo.Org, repo.Repo, repo.Developer);

    /// <summary>
    /// Opens the checkout with git.
    /// </summary>
    /// <exception cref="RepositoryNotFoundException">There is no checkout.</exception>
    public GitRepository Open(AltinnRepoEditingContext repo) => new(PathOf(repo));

    /// <summary>
    /// Clones the repository when the developer has no checkout of it. A failure to clone is left to the operation that
    /// needs the checkout, which reports that there is none.
    /// </summary>
    public void EnsureCloned(AltinnAuthenticatedRepoEditingContext repo) =>
        GitTelemetry.Trace(
            "git.ensure_cloned",
            repo,
            activity =>
            {
                bool existed = Directory.Exists(PathOf(repo));
                bool cloned = false;
                bool failed = false;
                if (!existed)
                {
                    try
                    {
                        remote.Clone(repo, PathOf(repo));
                        cloned = true;
                    }
                    catch (Exception exception)
                    {
                        activity?.AddException(exception);
                        activity.SetError("clone_failed_ignored");
                        failed = true;
                    }
                }

                activity?.SetTag(ServiceTelemetry.Attributes.Git.CloneCloned, cloned);
                activity?.SetTag(ServiceTelemetry.Attributes.Git.CloneFailureHandled, failed);
                activity?.SetTag(ServiceTelemetry.Attributes.Git.CloneRepoExisted, existed);
            }
        );

    /// <summary>
    /// Replaces the checkout, if there is one, with a clone of a repository.
    /// </summary>
    /// <param name="repo">The checkout to replace.</param>
    /// <param name="source">The repository to clone, which is another one when copying an app.</param>
    public void Replace(AltinnRepoEditingContext repo, AltinnAuthenticatedRepoEditingContext source)
    {
        Delete(repo);
        remote.Clone(source, PathOf(repo));
        using GitRepository git = Open(repo);
        remote.PointOriginAt(git, repo);
    }

    /// <summary>
    /// Deletes the checkout, if there is one.
    /// </summary>
    public void Delete(AltinnRepoEditingContext repo)
    {
        string path = PathOf(repo);
        if (!Directory.Exists(path))
        {
            return;
        }

        // Renaming is much faster than deleting, and a failure to delete the renamed folder does no harm.
        string renamedPath = $"{path}_SCHEDULED_FOR_DELETE_{DateTime.Now.Ticks}";
        Directory.Move(path, renamedPath);
        _ = Task.Run(() =>
        {
            try
            {
                DirectoryHelper.DeleteFilesAndDirectory(renamedPath);
            }
            catch (Exception exception)
            {
                logger.LogWarning(exception, "Failed to delete repository {Repo} for org {Org}.", repo.Repo, repo.Org);
            }
        });
    }

    /// <summary>
    /// Fetches every branch from Gitea.
    /// </summary>
    public void Fetch(AltinnAuthenticatedRepoEditingContext repo) =>
        GitTelemetry.Trace(
            "git.fetch",
            repo,
            _ =>
            {
                using GitRepository git = Open(repo);
                remote.Fetch(git, repo);
            }
        );

    /// <summary>
    /// The branch, its uncommitted changes and how it compares with origin as of the last fetch.
    /// </summary>
    public RepoStatus Status(AltinnRepoEditingContext repo) =>
        GitTelemetry.Trace(
            "git.status",
            repo,
            activity =>
            {
                RepoStatus status = new() { ContentStatus = [] };
                using GitRepository git = Open(repo);
                IReadOnlyList<(string FilePath, FileStatus State)>? files = git.RetrieveStatusUpdatingIndex(
                    out string? indexUpdateFailure
                );
                if (files is null)
                {
                    activity?.SetTag(ServiceTelemetry.Attributes.Git.StatusIndexUpdateFailure, indexUpdateFailure);
                    files = git.RetrieveStatus(new StatusOptions())
                        .Select(item => (item.FilePath, item.State))
                        .ToList();
                }

                foreach ((string filePath, FileStatus state) in files)
                {
                    RepositoryContent content = new()
                    {
                        FilePath = filePath,
                        FileStatus = (Enums.FileStatus)(int)state,
                    };
                    if (content.FileStatus == Enums.FileStatus.Conflicted)
                    {
                        status.RepositoryStatus = RepositoryStatus.MergeConflict;
                        status.HasMergeConflict = true;
                    }

                    status.ContentStatus.Add(content);
                }

                Branch head = git.Head;
                if (head.IsTracking)
                {
                    // Each TrackingDetails compares the histories again.
                    BranchTrackingDetails trackingDetails = head.TrackingDetails;
                    status.AheadBy = trackingDetails.AheadBy;
                    status.BehindBy = trackingDetails.BehindBy;
                }

                status.CurrentBranch = head.FriendlyName;
                activity.SetRepositoryStatus(status.RepositoryStatus);
                activity?.SetTag(ServiceTelemetry.Attributes.Git.Branch, status.CurrentBranch);
                activity?.SetTag(ServiceTelemetry.Attributes.Git.ContentStatusCount, status.ContentStatus.Count);
                activity?.SetTag(ServiceTelemetry.Attributes.Git.AheadBy, status.AheadBy);
                activity?.SetTag(ServiceTelemetry.Attributes.Git.BehindBy, status.BehindBy);
                return status;
            }
        );

    /// <summary>
    /// The uncommitted changes as patches, by file path.
    /// </summary>
    public Dictionary<string, string> Diff(AltinnRepoEditingContext repo) =>
        GitTelemetry.Trace(
            "git.diff",
            repo,
            _ =>
            {
                using GitRepository git = Open(repo);
                Dictionary<string, string> patches = [];
                Tree? head = git.Head?.Tip?.Tree;
                if (head is null)
                {
                    return patches;
                }

                using TreeChanges changes = git.Diff.Compare<TreeChanges>(head, DiffTargets.WorkingDirectory);
                foreach (TreeEntryChanges change in changes)
                {
                    using Patch patch = git.Diff.Compare<Patch>(head, DiffTargets.WorkingDirectory, [change.Path]);
                    patches[change.Path] = patch.Content;
                }

                return patches;
            }
        );

    /// <summary>
    /// The checked out branch.
    /// </summary>
    public CurrentBranchInfo CurrentBranch(AltinnRepoEditingContext repo) =>
        GitTelemetry.Trace(
            "git.current_branch",
            repo,
            _ =>
            {
                using GitRepository git = Open(repo);
                return new CurrentBranchInfo
                {
                    BranchName = git.Head.FriendlyName,
                    CommitSha = git.Head.Tip?.Sha,
                    IsTracking = git.Head.IsTracking,
                    RemoteName = git.Head.TrackedBranch?.FriendlyName,
                };
            }
        );

    /// <summary>
    /// Brings the commits on origin into the checked out branch.
    /// </summary>
    /// <returns>
    /// <see cref="RepositoryStatus.Ok"/>, <see cref="RepositoryStatus.MergeConflict"/> when the conflicts are left in
    /// the working directory for the user, or <see cref="RepositoryStatus.CheckoutConflict"/> when nothing changed
    /// because of uncommitted changes.
    /// </returns>
    public RepositoryStatus Pull(AltinnAuthenticatedRepoEditingContext repo)
    {
        using GitRepository git = Open(repo);
        return Pull(git, repo);
    }

    /// <inheritdoc cref="Pull(AltinnAuthenticatedRepoEditingContext)"/>
    public RepositoryStatus Pull(GitRepository git, AltinnAuthenticatedRepoEditingContext repo) =>
        GitTelemetry.Trace(
            "git.pull",
            repo,
            activity =>
            {
                bool isDirty = git.RetrieveStatus(new StatusOptions()).IsDirty;
                int conflictCount = git.Index.Conflicts.Count();
                activity?.SetTag(ServiceTelemetry.Attributes.Git.PullHeadBranchBefore, git.Head.FriendlyName);
                activity?.SetTag(ServiceTelemetry.Attributes.Git.PullIsDirtyBefore, isDirty);
                activity?.SetTag(ServiceTelemetry.Attributes.Git.PullConflictCountBefore, conflictCount);

                // A share or pull that met conflicts left them in the working directory for the user.
                RepositoryStatus result = conflictCount > 0 ? RepositoryStatus.MergeConflict : Pull(git, repo, isDirty);

                activity.SetRepositoryStatus(result);
                if (result != RepositoryStatus.Ok)
                {
                    activity.SetError(
                        result == RepositoryStatus.MergeConflict ? "merge_conflict" : "checkout_conflict"
                    );
                }

                return result;
            }
        );

    private RepositoryStatus Pull(GitRepository git, AltinnAuthenticatedRepoEditingContext repo, bool isDirty)
    {
        LibGit2Configuration.AssertSymbolicLinksDisabled(git.Config);
        remote.Fetch(git, repo);
        string branchName = git.Head.FriendlyName;
        Branch upstream = RequireOnOrigin(git, branchName);
        HistoryDivergence? divergence = git.ObjectDatabase.CalculateHistoryDivergence(git.Head.Tip, upstream.Tip);
        if ((divergence?.BehindBy ?? 0) == 0)
        {
            SetPullStatus(MergeStatus.UpToDate.ToString());
            return RepositoryStatus.Ok;
        }

        if ((divergence?.AheadBy ?? 0) > 0)
        {
            if (isDirty)
            {
                // Sharing brings in the remote changes together with the uncommitted ones.
                return RepositoryStatus.CheckoutConflict;
            }

            bool combined = Combine(git, repo) is CombineResult.Combined;
            SetPullStatus(combined ? "Combined" : MergeStatus.Conflicts.ToString());
            return combined ? RepositoryStatus.Ok : RepositoryStatus.MergeConflict;
        }

        try
        {
            // Fast-forwards to the commit the divergence was computed from. Pulling would fetch again, and a push to
            // origin in between would turn this into a merge commit.
            MergeResult merge = git.Merge(
                upstream.Tip,
                GitCommits.SignatureOf(repo.Developer),
                new MergeOptions { FastForwardStrategy = FastForwardStrategy.FastForwardOnly }
            );
            SetPullStatus(merge.Status.ToString());
            return RepositoryStatus.Ok;
        }
        catch (CheckoutConflictException exception)
        {
            Activity.Current?.AddException(exception);
            return RepositoryStatus.CheckoutConflict;
        }

        static void SetPullStatus(string status) =>
            Activity.Current?.SetTag(ServiceTelemetry.Attributes.Git.PullMergeStatus, status);
    }

    /// <summary>
    /// Commits the changes to the checked out branch and pushes it. When someone else pushed first, their commits are
    /// brought in below, which keeps the history linear where a pull would add a merge commit.
    /// </summary>
    public ShareResult Share(AltinnAuthenticatedRepoEditingContext repo, string? message) =>
        GitTelemetry.Trace(
            "git.share",
            repo,
            activity =>
            {
                using GitRepository git = Open(repo);
                string branchName = git.Head.Tip is null ? General.DefaultBranch : git.Head.FriendlyName;
                activity?.SetTag(ServiceTelemetry.Attributes.Git.Branch, branchName);
                activity?.SetTag(
                    ServiceTelemetry.Attributes.Git.CommitMessageEmpty,
                    string.IsNullOrWhiteSpace(message)
                );
                try
                {
                    return Share(git, repo, branchName, message);
                }
                catch (PushRefusedException exception)
                {
                    activity?.AddException(exception);
                    activity.SetError("push_refused");
                    return new ShareResult.Rejected(exception.Message);
                }
            }
        );

    private ShareResult Share(
        GitRepository git,
        AltinnAuthenticatedRepoEditingContext repo,
        string branchName,
        string? message
    )
    {
        try
        {
            return remote.CommitAllAndPush(git, repo, branchName, message)
                ? new ShareResult.Shared([])
                : new ShareResult.NothingToShare();
        }
        catch (NonFastForwardException)
        {
            // Someone else pushed first.
        }

        List<string> incomingFiles = [];
        for (int attempt = 1; ; attempt++)
        {
            switch (Combine(git, repo))
            {
                case CombineResult.Conflicts conflicts:
                    return new ShareResult.Conflict(conflicts.Files);
                case CombineResult.Combined combined:
                    incomingFiles.AddRange(combined.ChangedFiles);
                    break;
            }

            try
            {
                remote.Push(git, repo, branchName);
                return new ShareResult.Shared([.. incomingFiles]);
            }
            catch (NonFastForwardException) when (attempt < MaxPushAttempts)
            {
                // Someone pushed again while this combined.
            }
        }
    }

    /// <summary>
    /// Checks out a branch, from origin when there is no local one, unless there are uncommitted changes.
    /// </summary>
    public SwitchResult SwitchBranch(AltinnAuthenticatedRepoEditingContext repo, string branchName) =>
        GitTelemetry.Trace<SwitchResult>(
            "git.switch_branch",
            repo,
            activity =>
            {
                activity?.SetTag(ServiceTelemetry.Attributes.Git.TargetBranch, branchName);
                RepoStatus status = Status(repo);
                // The status lists ignored files too. They are no changes, and discarding keeps them.
                RepositoryContent[] uncommittedFiles = status
                    .ContentStatus.Where(content =>
                        content.FileStatus is not (Enums.FileStatus.Unaltered or Enums.FileStatus.Ignored)
                    )
                    .ToArray();
                if (uncommittedFiles.Length > 0)
                {
                    activity?.SetTag(ServiceTelemetry.Attributes.Git.CheckoutBlocked, true);
                    return new SwitchResult.UncommittedChanges(status.CurrentBranch, uncommittedFiles);
                }

                Fetch(repo);
                using (GitRepository git = Open(repo))
                {
                    CheckOut(git, branchName);
                }

                return new SwitchResult.Switched(Status(repo));
            }
        );

    /// <summary>
    /// Checks out a branch. A branch that is only on origin gets a local branch that tracks it.
    /// </summary>
    /// <exception cref="InvalidOperationException">There is no such branch.</exception>
    public static void CheckOut(GitRepository git, string branchName)
    {
        Branch? branch = LocalBranch(git, branchName);
        if (branch is null)
        {
            Branch onOrigin =
                GitRemote.BranchOnOrigin(git, branchName)
                ?? throw new InvalidOperationException($"Branch '{branchName}' not found in local or remote branches.");
            branch = GitRemote.TrackOrigin(git, git.CreateBranch(branchName, onOrigin.Tip));
        }

        LibGit2Configuration.AssertSymbolicLinksDisabled(git.Config);
        Commands.Checkout(git, branch);
    }

    /// <summary>
    /// Deletes a branch in Gitea and in the checkout, except the default branch and the one that is checked out.
    /// </summary>
    public DeleteBranchResult DeleteBranch(AltinnAuthenticatedRepoEditingContext repo, string branchName) =>
        GitTelemetry.Trace(
            "git.delete_branch",
            repo,
            activity =>
            {
                activity?.SetTag(ServiceTelemetry.Attributes.Git.Branch, branchName);
                if (branchName == General.DefaultBranch)
                {
                    return DeleteBranchResult.DefaultBranchProtected;
                }

                using GitRepository git = Open(repo);
                if (git.Head.FriendlyName == branchName)
                {
                    return DeleteBranchResult.CheckedOutBranchProtected;
                }

                bool deleted = remote.DeleteBranch(git, repo, branchName);
                if (LocalBranch(git, branchName) is not null)
                {
                    git.Branches.Remove(branchName);
                    deleted = true;
                }

                activity?.SetTag(ServiceTelemetry.Attributes.Git.BranchDeleted, deleted);
                return DeleteBranchResult.Success;
            }
        );

    /// <summary>
    /// Throws away every uncommitted change, and a merge that met conflicts.
    /// </summary>
    public void DiscardChanges(AltinnRepoEditingContext repo) =>
        GitTelemetry.Trace(
            "git.discard_changes",
            repo,
            _ =>
            {
                using GitRepository git = Open(repo);
                LibGit2Configuration.AssertSymbolicLinksDisabled(git.Config);
                git.Reset(ResetMode.Hard, git.Head.Tip);
                git.RemoveUntrackedFiles();
                AssistantAttribution.Clear(git.Info.Path);
            }
        );

    /// <summary>
    /// The local branch with a name. The indexer would also find a branch on origin by a part of its name.
    /// </summary>
    public static Branch? LocalBranch(GitRepository git, string branchName) =>
        git.Branches.FirstOrDefault(branch => !branch.IsRemote && branch.FriendlyName == branchName);

    /// <summary>
    /// Puts the local commits of the checked out branch on top of the ones on origin as one commit, and updates the files with what origin has.
    /// </summary>
    internal CombineResult Combine(GitRepository git, AltinnAuthenticatedRepoEditingContext repo) =>
        GitTelemetry.Trace<CombineResult>(
            "git.combine",
            repo,
            activity =>
            {
                string branchName = git.Head.FriendlyName;
                activity?.SetTag(ServiceTelemetry.Attributes.Git.Branch, branchName);
                remote.Fetch(git, repo);
                Branch upstream = RequireOnOrigin(git, branchName);
                Commit originalTip = git.Head.Tip;
                LibGit2Configuration.AssertSymbolicLinksDisabled(git.Config);
                Signature signature = GitCommits.SignatureOf(repo.Developer);
                Commit[] localCommits = GetLocalCommits(git, upstream);
                // Commits fetched from Gitea become local when someone rewrites the branch there. A message in
                // another encoding than UTF-8 would be garbled in a combined commit, so such commits are merged.
                bool combine = localCommits.All(commit => IsUtf8(commit.Encoding));
                // LibGit2Sharp's merge updates the files, with the checks that keep uncommitted and untracked files.
                // Studio changes only the history afterwards.
                MergeResult merge = git.Merge(
                    upstream.Tip,
                    signature,
                    new MergeOptions
                    {
                        FastForwardStrategy = FastForwardStrategy.NoFastForward,
                        CommitOnSuccess = !combine,
                    }
                );
                if (merge.Status == MergeStatus.Conflicts)
                {
                    // The conflicts stay in the working directory for the conflict screen.
                    activity?.SetTag(ServiceTelemetry.Attributes.Git.CombineStatus, "conflicts");
                    activity.SetError("combine_conflicts");
                    return new CombineResult.Conflicts([
                        .. git
                            .Index.Conflicts.Select(conflict =>
                                (conflict.Ours ?? conflict.Theirs ?? conflict.Ancestor).Path
                            )
                            .Distinct(),
                    ]);
                }

                if (merge.Status == MergeStatus.UpToDate)
                {
                    activity?.SetTag(ServiceTelemetry.Attributes.Git.CombineStatus, "up_to_date");
                    return new CombineResult.Combined([]);
                }

                if (combine)
                {
                    CommitMergeOnTopOf(git, originalTip, upstream.Tip, localCommits, signature);
                }

                using TreeChanges changes = git.Diff.Compare<TreeChanges>(originalTip.Tree, git.Head.Tip.Tree);
                ValueList<string> changedFiles = [.. changes.Select(change => change.Path)];
                activity?.SetTag(ServiceTelemetry.Attributes.Git.CombineStatus, combine ? "combined" : "merged");
                activity?.SetTag(ServiceTelemetry.Attributes.Git.ContentStatusCount, changedFiles.Count);
                return new CombineResult.Combined(changedFiles);
            }
        );

    private static Commit[] GetLocalCommits(GitRepository git, Branch upstream) =>
        git
            .Commits.QueryBy(
                new CommitFilter
                {
                    IncludeReachableFrom = git.Head,
                    ExcludeReachableFrom = upstream,
                    SortBy = CommitSortStrategies.Topological | CommitSortStrategies.Reverse,
                }
            )
            .ToArray();

    // Replaces the merge that is in progress with one commit on top of the remote branch, so that the history stays
    // linear and the files are exactly what the merge gave. A share has one local commit. Several are left only by
    // shares that failed, and they become one. The index already holds the merged files, so only the merge state and
    // the branch change. Ending the merge first means that a failure leaves either the merge, which the next share
    // commits, or the merged files as uncommitted changes, which the next share combines again.
    private static void CommitMergeOnTopOf(
        GitRepository git,
        Commit originalTip,
        Commit onto,
        Commit[] localCommits,
        Signature committer
    )
    {
        Tree mergedTree = git.ObjectDatabase.CreateTree(git.Index);
        Commit target =
            localCommits.Length == 0 || mergedTree.Id == onto.Tree.Id
                ? onto
                : git.ObjectDatabase.CreateCommit(
                    localCommits[^1].Author,
                    committer,
                    string.Join("\n\n", localCommits.Select(commit => commit.Message.TrimEnd())) + "\n",
                    mergedTree,
                    [onto],
                    prettifyMessage: false
                );
        string branchReference = git.Head.CanonicalName;
        // LibGit2Sharp cannot end a merge without resetting the index, which would drop files staged meanwhile.
        // MERGE_HEAD goes last, because it is what marks the merge.
        foreach (string mergeFile in new[] { "MERGE_MSG", "MERGE_MODE", "MERGE_HEAD" })
        {
            File.Delete(Path.Join(git.Info.Path, mergeFile));
        }

        // Requests outside the repository lock can commit meanwhile. Keeping their commit loses nothing, and the request's
        // own push usually publishes it. LibGit2Sharp cannot make the check and the move one step, so a commit in
        // between the two is still replaced, but its files stay staged for the next share.
        LibGit2Sharp.Reference branch = git.Refs[branchReference];
        if (branch.TargetIdentifier != originalTip.Sha)
        {
            throw new InvalidOperationException($"'{branchReference}' changed while Studio combined it.");
        }

        git.Refs.UpdateTarget(branch, target.Id, "studio: combine local commits");
    }

    private static Branch RequireOnOrigin(GitRepository git, string branchName) =>
        GitRemote.BranchOnOrigin(git, branchName)
        ?? throw new BranchNotFoundException($"Remote branch 'origin/{branchName}' not found locally.");

    private static bool IsUtf8(string? encoding) =>
        encoding is null || string.Equals(encoding, "UTF-8", StringComparison.OrdinalIgnoreCase);

    internal abstract record CombineResult
    {
        /// <summary>The files that combining changed in the working directory.</summary>
        public sealed record Combined(ValueList<string> ChangedFiles) : CombineResult;

        /// <summary>The files with conflicts, which stay in the working directory for the conflict screen.</summary>
        public sealed record Conflicts(ValueList<string> Files) : CombineResult;
    }
}
