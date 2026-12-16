using Altinn.Studio.Cli.UpgradeV2;
using Altinn.Studio.Common.Domain.App;
using Altinn.Studio.StudioctlServer.Studioctl;
using LibGit2Sharp;

namespace Altinn.Studio.Cli.Upgrade;

/// <summary>
/// Git helpers on top of LibGit2Sharp.
/// </summary>
internal static class GitOperations
{
    /// <summary>
    /// Whether the working tree of the repository containing <paramref name="path"/> is confirmed clean — no
    /// staged, unstaged or untracked changes. A path deliberately outside git counts as clean. Anything we
    /// cannot confirm is not clean: local changes leave <paramref name="error"/> <c>null</c>, while a
    /// repository we cannot read reports the git failure in <paramref name="error"/>.
    /// </summary>
    public static bool IsWorkingTreeClean(string path, out string? error)
    {
        error = null;

        try
        {
            using var repo = TryOpenRepository(path);
            if (repo is null)
            {
                return true;
            }

            return !repo.RetrieveStatus().IsDirty;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            error = ex.Message;
            return false;
        }
    }

    /// <summary>
    /// A move is a create and a delete. If Git would ignore the new file, applying both
    /// and staging only the deletion would lose part of the app in the next commit.
    /// </summary>
    public static Finding? CheckNewFiles(string root, IReadOnlyList<AppFileChange> changes, CancellationToken token)
    {
        if (!changes.Any(change => change.Operation == FileOperation.Create))
            return null;
        using var repo = TryOpenRepository(root);
        if (repo is null)
            return null;

        foreach (var change in changes)
        {
            token.ThrowIfCancellationRequested();
            if (
                change.Operation == FileOperation.Create
                && repo.Ignore.IsPathIgnored(RepositoryPath(repo, root, change.Path))
            )
                return IgnoredDestination(change);
        }
        return null;
    }

    private static Finding IgnoredDestination(AppFileChange change) =>
        Finding.Failed(
            "git.ignoredDestination",
            $"Git ignores {change.Path}. No upgrade changes were staged. Check the ignore rules for this path.",
            AppPath.TryParse(change.Path, out var path) ? [new Evidence(path)] : default
        );

    private static string RepositoryPath(Repository repo, string root, string path) =>
        Path.GetRelativePath(repo.Info.WorkingDirectory, Path.Combine(root, path))
            .Replace(Path.DirectorySeparatorChar, '/');

    /// <summary>
    /// Add only verified app paths, even if another file changed after the clean-tree check.
    /// Build the index in memory and write it once after checking every path.
    /// </summary>
    public static Finding StageChanges(
        string root,
        IEnumerable<AppFileChange> applied,
        Action<string> recordStaged,
        CancellationToken token
    )
    {
        using var repo = TryOpenRepository(root);
        if (repo is null)
        {
            return Finding.Unchanged("git.noRepository", "Not a git repository - leaving changes unstaged");
        }

        var staged = new Dictionary<string, AppFileChange>(StringComparer.Ordinal);
        foreach (var change in applied)
        {
            token.ThrowIfCancellationRequested();
            var path = RepositoryPath(repo, root, change.Path);
            var status = repo.RetrieveStatus(path);
            if (status.HasFlag(FileStatus.Ignored))
            {
                // Never force an ignored file into Git. A pre-existing ignored local file remains local.
                if (change.Operation == FileOperation.Create)
                    return IgnoredDestination(change);
                continue;
            }

            if (change.Operation == FileOperation.Delete)
                repo.Index.Remove(path);
            else
                repo.Index.Add(path);
            staged.Add(path, change);
        }

        token.ThrowIfCancellationRequested();
        if (staged.Count != 0)
            repo.Index.Write();
        // Publication is complete even if computing the display count below fails.
        foreach (var change in staged.Values)
            recordStaged(change.Path);

        // Git can report a delete plus an addition as one rename. Keep per-path receipts
        // while counting the same changes the developer sees in the index.
        using var diff = repo.Diff.Compare<TreeChanges>(repo.Head.Tip?.Tree, DiffTargets.Index);
        var count = diff.Count(change => staged.ContainsKey(change.Path) || staged.ContainsKey(change.OldPath));
        return Finding.Checked(
            "git.staged",
            $"Staged the {count} updated file(s) - run 'git status' for overview and 'git diff --cached' to review them"
        );
    }

    /// <summary>
    /// Opens the repository containing <paramref name="path"/>, or <c>null</c> when <paramref name="path"/> is
    /// not inside a git repository.
    /// </summary>
    private static Repository? TryOpenRepository(string path)
    {
        var repoPath = Repository.Discover(path);
        return string.IsNullOrEmpty(repoPath) ? null : new Repository(repoPath);
    }
}
