using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using Altinn.Studio.Designer.Configuration;
using Altinn.Studio.Designer.Constants;
using Altinn.Studio.Designer.Exceptions.SourceControl;
using Altinn.Studio.Designer.Helpers.Extensions;
using Altinn.Studio.Designer.Models;
using Altinn.Studio.Designer.Services.Interfaces;
using Altinn.Studio.Designer.Telemetry;
using LibGit2Sharp;
using GitRepository = LibGit2Sharp.Repository;

namespace Altinn.Studio.Designer.Services.Implementation.Checkouts;

/// <summary>
/// The git operations that involve the repository in Gitea. It takes no lock, so its callers must see to that nothing
/// else uses the clone.
/// </summary>
internal sealed class GitRemote(
    ServiceRepositorySettings repositorySettings,
    IGitServerAuthHeadersProvider authHeadersProvider
)
{
    private const string Origin = "origin";

    /// <summary>
    /// Clones the repository into a folder that does not exist yet.
    /// </summary>
    public void Clone(AltinnAuthenticatedRepoEditingContext repo, string path) =>
        GitTelemetry.Trace(
            "git.clone",
            repo,
            _ =>
            {
                CloneOptions options = new();
                options.FetchOptions.CredentialsProvider = CredentialsFor(repo);
                options.FetchOptions.CustomHeaders = HeadersFor(repo);
                GitRepository.Clone(UrlOf(repo), path, options);
            }
        );

    /// <summary>
    /// Fetches every branch.
    /// </summary>
    /// <param name="git">The clone to fetch into.</param>
    /// <param name="repo">The repository to authenticate for.</param>
    /// <param name="prune">
    /// Whether to forget the branches that are gone from the remote. Otherwise they are still found under origin.
    /// </param>
    public void Fetch(GitRepository git, AltinnAuthenticatedRepoEditingContext repo, bool prune = false)
    {
        FetchOptions options = new()
        {
            CredentialsProvider = CredentialsFor(repo),
            CustomHeaders = HeadersFor(repo),
            Prune = prune ? true : null,
        };

        foreach (Remote remote in git.Network.Remotes)
        {
            IEnumerable<string> refSpecs = remote.FetchRefSpecs.Select(refSpec => refSpec.Specification);
            try
            {
                Commands.Fetch(git, remote.Name, refSpecs, options, string.Empty);
            }
            catch (LibGit2SharpException exception)
                when (exception.Message.Contains($"refs/remotes/{remote.Name}/", StringComparison.Ordinal)
                    && !TrackingRefsAreLocked(git, remote.Name)
                )
            {
                // When a remote branch is replaced by one nested under or above it, such as develop by develop/test,
                // the stale tracking ref is in the way. Git's fetch --prune removes stale refs before it writes new
                // ones, but libgit2 prunes afterwards. Tracking refs only mirror the remote, so fetch writes them again.
                RemoveTrackingRefs(git, remote.Name);
                Activity.Current?.SetTag(ServiceTelemetry.Attributes.Git.FetchTrackingRefsRebuilt, true);
                Commands.Fetch(git, remote.Name, refSpecs, options, string.Empty);
            }
        }
    }

    /// <summary>
    /// Commits every change in the working directory to the checked out branch, and pushes the branch when that made a
    /// commit or earlier commits are not on the remote.
    /// </summary>
    /// <returns>Whether there was anything to push.</returns>
    /// <exception cref="NonFastForwardException">The remote branch has commits that the local one lacks.</exception>
    /// <exception cref="PushRefusedException">The remote refused to change the branch.</exception>
    public bool CommitAllAndPush(
        GitRepository git,
        AltinnAuthenticatedRepoEditingContext repo,
        string branchName,
        string? message
    )
    {
        Activity? activity = Activity.Current;
        bool isDirty = git.RetrieveStatus().IsDirty;
        activity?.SetTag(ServiceTelemetry.Attributes.Git.CommitIsDirty, isDirty);
        Commit? commit = null;
        if (isDirty)
        {
            PointUnbornHeadAt(git, branchName);
            commit = GitCommits.CommitAll(git, repo.Developer, message);
            activity?.SetTag(ServiceTelemetry.Attributes.Git.CommitSha, commit.Sha);
        }

        // A share that failed after committing leaves commits that only a push publishes.
        bool push = commit is not null || HasCommitsNotOnOrigin(git, branchName);
        activity?.SetTag(ServiceTelemetry.Attributes.Git.CommitCreated, commit is not null);
        activity?.SetTag(
            ServiceTelemetry.Attributes.Git.CommitPushTarget,
            !push ? "none"
                : branchName == General.DefaultBranch ? "default"
                : "feature"
        );
        if (push)
        {
            Push(git, repo, branchName);
        }

        return push;
    }

    /// <summary>
    /// Pushes a branch and makes it track the one on the remote.
    /// </summary>
    /// <exception cref="NonFastForwardException">The remote branch has commits that the local one lacks.</exception>
    /// <exception cref="PushRefusedException">The remote refused to change the branch.</exception>
    public void Push(GitRepository git, AltinnAuthenticatedRepoEditingContext repo, string branchName)
    {
        PointOriginAt(git, repo);
        Branch branch =
            git.Branches[branchName]
            ?? throw new BranchNotFoundException(
                $"Branch '{branchName}' not found in local repository. Cannot push non-existing branch."
            );
        branch = TrackOrigin(git, branch);
        PushAndRequireAcceptance(repo, branchName, options => git.Network.Push(branch, options));
    }

    /// <summary>
    /// Deletes a branch on the remote, if it is there.
    /// </summary>
    /// <returns>Whether there was a branch to delete.</returns>
    /// <exception cref="PushRefusedException">The remote refused to delete the branch.</exception>
    public bool DeleteBranch(GitRepository git, AltinnAuthenticatedRepoEditingContext repo, string branchName)
    {
        // Without pruning, a branch someone else deleted is still found, and the remote refuses to delete it.
        Fetch(git, repo, prune: true);
        if (BranchOnOrigin(git, branchName) is null)
        {
            return false;
        }

        PushAndRequireAcceptance(
            repo,
            branchName,
            options => git.Network.Push(git.Network.Remotes[Origin], $":refs/heads/{branchName}", options)
        );
        return true;
    }

    /// <summary>
    /// The remote's branch as of the last fetch.
    /// </summary>
    public static Branch? BranchOnOrigin(GitRepository git, string branchName) =>
        git.Branches[$"refs/remotes/{Origin}/{branchName}"];

    /// <summary>
    /// Makes a local branch track the one with the same name on the remote.
    /// </summary>
    public static Branch TrackOrigin(GitRepository git, Branch branch) =>
        git.Branches.Update(
            branch,
            updater =>
            {
                updater.Remote = Origin;
                updater.UpstreamBranch = $"refs/heads/{branch.FriendlyName}";
            }
        );

    /// <summary>
    /// Makes origin the repository's URL. A clone made against another server, such as when switching between running
    /// Designer locally and in a container, would otherwise fetch from it and push to it.
    /// </summary>
    public void PointOriginAt(GitRepository git, AltinnRepoContext repo)
    {
        string url = UrlOf(repo);
        Remote remote = git.Network.Remotes[Origin];
        if (!remote.Url.Equals(url, StringComparison.Ordinal) || !remote.PushUrl.Equals(url, StringComparison.Ordinal))
        {
            git.Network.Remotes.Update(
                Origin,
                updater =>
                {
                    updater.Url = url;
                    updater.PushUrl = url;
                }
            );
        }
    }

    /// <summary>
    /// Runs a push and throws when the remote refuses it. LibGit2Sharp only throws when the push does not complete,
    /// and otherwise gives a refusal, such as of a protected branch, to a handler.
    /// </summary>
    private void PushAndRequireAcceptance(
        AltinnAuthenticatedRepoEditingContext repo,
        string branchName,
        Action<PushOptions> push
    )
    {
        List<string> refusals = [];
        push(
            new PushOptions
            {
                CredentialsProvider = CredentialsFor(repo),
                CustomHeaders = HeadersFor(repo),
                OnPushStatusError = error => refusals.Add(error.Message ?? string.Empty),
            }
        );
        if (refusals.Count > 0)
        {
            throw new PushRefusedException(
                $"The remote refused to change branch '{branchName}': {string.Join("; ", refusals)}"
            );
        }
    }

    private static bool HasCommitsNotOnOrigin(GitRepository git, string branchName)
    {
        Commit? tip = git.Branches[branchName]?.Tip;
        if (tip is null)
        {
            return false;
        }

        Commit? remoteTip = BranchOnOrigin(git, branchName)?.Tip;
        return remoteTip is null || git.ObjectDatabase.CalculateHistoryDivergence(tip, remoteTip).AheadBy > 0;
    }

    private static void PointUnbornHeadAt(GitRepository git, string branchName)
    {
        if (git.Head.Tip is null && git.Head.FriendlyName != branchName)
        {
            git.Refs.UpdateTarget("HEAD", $"refs/heads/{branchName}");
        }
    }

    private static bool TrackingRefsAreLocked(GitRepository git, string remoteName)
    {
        // A writer holds the refs, or one crashed while holding them. Removing them would stop half way.
        string trackingRefsDirectory = Path.Join(git.Info.Path, "refs", "remotes", remoteName);
        return File.Exists(Path.Join(git.Info.Path, "packed-refs.lock"))
            || (
                Directory.Exists(trackingRefsDirectory)
                && Directory.EnumerateFiles(trackingRefsDirectory, "*.lock", SearchOption.AllDirectories).Any()
            );
    }

    private static void RemoveTrackingRefs(GitRepository git, string remoteName)
    {
        // Keeps symbolic refs such as origin/HEAD, which fetch doesn't write.
        List<DirectReference> trackingRefs = git
            .Refs.FromGlob($"refs/remotes/{remoteName}/*")
            .OfType<DirectReference>()
            .ToList();
        foreach (DirectReference trackingRef in trackingRefs)
        {
            git.Refs.Remove(trackingRef);
        }
    }

    private string UrlOf(AltinnRepoContext repo) =>
        new Uri(repositorySettings.RepositoryBaseURL).Append($"{repo.Org}/{repo.Repo}.git").ToString();

    private static LibGit2Sharp.Handlers.CredentialsHandler? CredentialsFor(
        AltinnAuthenticatedRepoEditingContext repo
    ) =>
        repo.MustUseTokenAuth
            ? (_, _, _) =>
                new UsernamePasswordCredentials { Username = repo.DeveloperAppToken, Password = string.Empty }
            : null;

    private string[] HeadersFor(AltinnAuthenticatedRepoEditingContext repo) =>
        repo.MustUseTokenAuth
            ? []
            : authHeadersProvider.GetAuthHeaders().Select(header => $"{header.Key}: {header.Value}").ToArray();
}
