using Altinn.Studio.Cli.Upgrade;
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
    /// A move is a create and a delete. If Git would ignore the new file, applying both
    /// and staging only the deletion would lose part of the app in the next commit.
    /// </summary>
    public static Finding? CheckNewFiles(string root, IReadOnlyList<FileChange> changes, CancellationToken token)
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
                && repo.Ignore.IsPathIgnored(RepositoryPath(repo, root, change.Path.Value))
            )
                return IgnoredDestination(change);
        }
        return null;
    }

    private static Finding IgnoredDestination(FileChange change) =>
        Finding.Failed(
            "git.ignoredDestination",
            $"Git ignores {change.Path.Value}. No upgrade changes were staged. Check the ignore rules for this path.",
            [new Evidence(change.Path)]
        );

    private static string RepositoryPath(Repository repo, string root, string path) =>
        Path.GetRelativePath(repo.Info.WorkingDirectory, Path.Combine(root, path))
            .Replace(Path.DirectorySeparatorChar, '/');

    /// <summary>
    /// Add only verified app paths, even if another file changed after the clean-tree check.
    /// Build the index in memory and write it once after checking every path.
    /// </summary>
    public static Finding StageChanges(string root, IEnumerable<FileChange> applied, CancellationToken token)
    {
        using var repo = TryOpenRepository(root);
        if (repo is null)
        {
            return Finding.Unchanged("git.noRepository", "Not a git repository - leaving changes unstaged");
        }

        var staged = new Dictionary<string, Evidence>(StringComparer.Ordinal);
        foreach (var change in applied)
        {
            token.ThrowIfCancellationRequested();
            var path = RepositoryPath(repo, root, change.Path.Value);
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
            staged.Add(path, new Evidence(change.Path));
        }

        token.ThrowIfCancellationRequested();
        if (staged.Count != 0)
            repo.Index.Write();

        // Git can report a delete plus an addition as one rename.
        using var diff = repo.Diff.Compare<TreeChanges>(repo.Head.Tip?.Tree, DiffTargets.Index);
        var indexChanges = diff.Where(change => staged.ContainsKey(change.Path) || staged.ContainsKey(change.OldPath))
            .ToArray();
        var paths = indexChanges
            .SelectMany(change => new[] { change.Path, change.OldPath })
            .ToHashSet(StringComparer.Ordinal);
        return Finding.Checked(
            "git.staged",
            $"Staged the {indexChanges.Length} updated file(s) - run 'git status' for overview and 'git diff --cached' to review them",
            [.. staged.Where(entry => paths.Contains(entry.Key)).Select(entry => entry.Value)]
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
