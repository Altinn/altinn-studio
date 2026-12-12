using Altinn.Studio.StudioctlServer.Upgrades;
using LibGit2Sharp;

namespace Altinn.Studio.StudioctlServer.Studioctl;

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
    /// Add only verified app paths, even if another file changed after the clean-tree check.
    /// Build the index in memory and write it once after checking every path.
    /// </summary>
    public static UpgradeMessage StageChanges(string root, IEnumerable<UpgradeReceipt> changes)
    {
        using var repo = TryOpenRepository(root);
        if (repo is null)
        {
            return new UpgradeMessage("Not a git repository - leaving changes unstaged", UpgradeMessageStatus.Skip);
        }

        var staged = new Dictionary<string, UpgradeReceipt>(StringComparer.Ordinal);
        foreach (var change in changes.Where(change => change.Applied))
        {
            var file = Path.Combine(root, change.Path);
            var path = Path.GetRelativePath(repo.Info.WorkingDirectory, file).Replace(Path.DirectorySeparatorChar, '/');
            var status = repo.RetrieveStatus(path);
            if (status.HasFlag(FileStatus.Ignored))
                continue;
            const FileStatus inIndex =
                FileStatus.NewInIndex
                | FileStatus.ModifiedInIndex
                | FileStatus.DeletedFromIndex
                | FileStatus.RenamedInIndex
                | FileStatus.TypeChangeInIndex
                | FileStatus.Conflicted;
            if ((status & inIndex) != 0 || !change.Proposal.MatchesProposedContent(root))
                throw new IOException($"Cannot stage {change.Path} because it changed during the upgrade.");

            if (change.AfterHash is null)
                repo.Index.Remove(path);
            else
                repo.Index.Add(path);
            staged.Add(path, change);
        }

        if (staged.Count != 0)
            repo.Index.Write();
        foreach (var change in staged.Values)
            change.Staged = true;

        // Git can report a delete plus an addition as one rename. Keep per-path receipts
        // while counting the same changes the developer sees in the index.
        using var diff = repo.Diff.Compare<TreeChanges>(repo.Head.Tip?.Tree, DiffTargets.Index);
        var count = diff.Count(change => staged.ContainsKey(change.Path) || staged.ContainsKey(change.OldPath));
        return new UpgradeMessage(
            $"Staged the {count} updated file(s) - run 'git status' for overview and 'git diff --cached' to review them",
            UpgradeMessageStatus.Ok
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
