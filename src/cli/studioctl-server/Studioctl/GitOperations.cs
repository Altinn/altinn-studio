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
    public static UpgradeFinding? CheckNewFiles(
        string root,
        IReadOnlyList<UpgradeChange> changes,
        CancellationToken token
    )
    {
        if (!changes.Any(change => change.BeforeHash is null))
            return null;
        using var repo = TryOpenRepository(root);
        if (repo is null)
            return null;

        foreach (var change in changes)
        {
            token.ThrowIfCancellationRequested();
            if (change.BeforeHash is null && repo.Ignore.IsPathIgnored(RepositoryPath(repo, root, change.Path)))
                return IgnoredDestination(change);
        }
        return null;
    }

    private static UpgradeFinding IgnoredDestination(UpgradeChange change) =>
        UpgradeFinding.Failed(
            "git.ignoredDestination",
            $"Git ignores {change.Path}. No upgrade changes were staged. Check the ignore rules for this path.",
            [UpgradeEvidence.File(change.Path)]
        );

    private static string RepositoryPath(Repository repo, string root, string path) =>
        Path.GetRelativePath(repo.Info.WorkingDirectory, Path.Combine(root, path))
            .Replace(Path.DirectorySeparatorChar, '/');

    /// <summary>
    /// Add only verified app paths, even if another file changed after the clean-tree check.
    /// Build the index in memory and write it once after checking every path.
    /// </summary>
    public static UpgradeFinding StageChanges(
        string root,
        IEnumerable<UpgradeChange> applied,
        Action<string> recordStaged,
        CancellationToken token
    )
    {
        using var repo = TryOpenRepository(root);
        if (repo is null)
        {
            return UpgradeFinding.Skip("git.noRepository", "Not a git repository - leaving changes unstaged");
        }

        var staged = new Dictionary<string, UpgradeChange>(StringComparer.Ordinal);
        foreach (var change in applied)
        {
            token.ThrowIfCancellationRequested();
            var path = RepositoryPath(repo, root, change.Path);
            var status = repo.RetrieveStatus(path);
            if (status.HasFlag(FileStatus.Ignored))
            {
                // Ignore rules can change during application. Never force an ignored file
                // into Git. A pre-existing ignored local file remains local.
                if (change.BeforeHash is null)
                    return IgnoredDestination(change);
                continue;
            }
            const FileStatus inIndex =
                FileStatus.NewInIndex
                | FileStatus.ModifiedInIndex
                | FileStatus.DeletedFromIndex
                | FileStatus.RenamedInIndex
                | FileStatus.TypeChangeInIndex
                | FileStatus.Conflicted;
            if ((status & inIndex) != 0 || !change.MatchesProposedContent(root))
                return UpgradeFinding.Failed(
                    "git.concurrentEdit",
                    $"Cannot stage {change.Path} because it changed during the upgrade.",
                    [UpgradeEvidence.File(change.Path)]
                );

            if (change.AfterHash is null)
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
        return UpgradeFinding.Checked(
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
