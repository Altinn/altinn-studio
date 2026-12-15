using System.Text.Json;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.Upgrade;

/// <summary>
/// NuGet can update a project's lock even when restore reports missing packages. Limit that
/// exception to the conventional file next to the project and the lifetime of one restore.
/// </summary>
internal sealed class NuGetLockFile
{
    private readonly string _root;
    private readonly IReadOnlyList<(AppPath Path, byte[]? Before)> _entries;

    private NuGetLockFile(string root, IReadOnlyList<(AppPath Path, byte[]? Before)> entries)
    {
        _root = root;
        _entries = entries;
    }

    internal static NuGetLockFile Capture(string root, string projectFile)
    {
        var project = Path.GetFullPath(projectFile, root);
        var caseInsensitive = UpgradeWorkspace.IsCaseInsensitive(root);
        var seen = new HashSet<string>(caseInsensitive ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        var paths = new List<AppPath>();
        void AddDirectory(string? directory)
        {
            if (directory is null)
                return;
            var lockPath = Path.Join(directory, AppPaths.PackagesLockFileName);
            var relative = Path.GetRelativePath(root, lockPath).Replace(Path.DirectorySeparatorChar, '/');
            if (AppPath.TryParse(relative, out var appPath) && seen.Add(appPath.Value))
                paths.Add(appPath);
        }

        AddDirectory(Path.GetDirectoryName(project));
        if (Directory.Exists(root))
        {
            foreach (var csproj in EnumerateProjects(root))
                AddDirectory(Path.GetDirectoryName(csproj));
        }

        paths.Sort();
        var entries = paths.Select(path => (path, Read(UpgradeWorkspace.ResolvePath(root, path)))).ToArray();
        return new NuGetLockFile(root, entries);
    }

    internal void Collect(Action<AppPath, byte[]?, byte[]>? recordWrite)
    {
        List<WorkspaceEdit>? rollbacks = null;
        foreach (var (appPath, before) in _entries)
        {
            var fullPath = UpgradeWorkspace.ResolvePath(_root, appPath);
            var after = Read(fullPath);
            if (
                after is null && before is null
                || after is not null && before is not null && after.AsSpan().SequenceEqual(before)
            )
                continue;
            if (after is null || !IsLockFile(after))
                throw new InvalidDataException($"Restore deleted or invalidated {appPath.Value}.");

            if (recordWrite is null)
            {
                rollbacks ??= [];
                rollbacks.Add(
                    before is null
                        ? WorkspaceEdit.Delete(appPath, after)
                        : WorkspaceEdit.Replace(appPath, after, before)
                );
            }
            else
            {
                // Dependency resolution owns the lockfile update: record the already-on-disk transition directly.
                recordWrite(appPath, before, after);
            }
        }

        // Analysis restores have no edit owner: roll back NuGet's lockfile writes so the workspace stays untouched.
        if (rollbacks is { Count: > 0 })
            UpgradeWorkspace.ApplyDirect(_root, rollbacks);
    }

    private static IEnumerable<string> EnumerateProjects(string root)
    {
        var stack = new Stack<DirectoryInfo>();
        stack.Push(new DirectoryInfo(root));
        while (stack.Count > 0)
        {
            var current = stack.Pop();
            foreach (var entry in current.EnumerateFileSystemInfos())
            {
                if (entry.Attributes.HasFlag(FileAttributes.ReparsePoint))
                    continue;
                if (entry is DirectoryInfo directory)
                {
                    if (
                        directory.Name.Equals(".git", StringComparison.OrdinalIgnoreCase)
                        || directory.Name.Equals(".vs", StringComparison.OrdinalIgnoreCase)
                        || directory.Name.Equals("bin", StringComparison.OrdinalIgnoreCase)
                        || directory.Name.Equals("obj", StringComparison.OrdinalIgnoreCase)
                    )
                        continue;
                    stack.Push(directory);
                }
                else if (entry.Name.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase))
                {
                    yield return entry.FullName;
                }
            }
        }
    }

    private static byte[]? Read(string path) => File.Exists(path) ? File.ReadAllBytes(path) : null;

    private static bool IsLockFile(byte[] bytes)
    {
        try
        {
            using var document = JsonDocument.Parse(bytes);
            var root = document.RootElement;
            return root.ValueKind == JsonValueKind.Object
                && root.TryGetProperty("version", out var version)
                && version.ValueKind == JsonValueKind.Number
                && version.TryGetInt32(out var value)
                && value > 0
                && root.TryGetProperty("dependencies", out var dependencies)
                && dependencies.ValueKind == JsonValueKind.Object;
        }
        catch (JsonException)
        {
            return false;
        }
    }
}
