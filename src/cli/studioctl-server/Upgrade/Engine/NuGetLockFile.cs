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
    private readonly IReadOnlyList<(string Relative, byte[]? Before)> _entries;

    private NuGetLockFile(string root, IReadOnlyList<(string Relative, byte[]? Before)> entries)
    {
        _root = root;
        _entries = entries;
    }

    internal static NuGetLockFile Capture(string root, string projectFile)
    {
        var project = Path.GetFullPath(projectFile, root);
        var seen = new HashSet<string>(
            OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()
                ? StringComparer.OrdinalIgnoreCase
                : StringComparer.Ordinal
        );
        var relatives = new List<string>();
        void AddDirectory(string? directory)
        {
            if (directory is null)
                return;
            var lockPath = Path.Join(directory, AppPaths.PackagesLockFileName);
            var relative = Path.GetRelativePath(root, lockPath).Replace(Path.DirectorySeparatorChar, '/');
            if (seen.Add(relative))
                relatives.Add(relative);
        }

        AddDirectory(Path.GetDirectoryName(project));
        if (Directory.Exists(root))
        {
            foreach (var csproj in EnumerateProjects(root))
                AddDirectory(Path.GetDirectoryName(csproj));
        }

        relatives.Sort(StringComparer.Ordinal);
        var entries = relatives
            .Select(relative => (relative, Read(UpgradeWorkspace.ResolvePath(root, relative))))
            .ToArray();
        return new NuGetLockFile(root, entries);
    }

    internal void Collect(Action<string, byte[]?, byte[]>? recordWrite)
    {
        List<WorkspaceEdit>? rollbacks = null;
        foreach (var (relative, before) in _entries)
        {
            var path = UpgradeWorkspace.ResolvePath(_root, relative);
            var after = Read(path);
            if (
                after is null && before is null
                || after is not null && before is not null && after.AsSpan().SequenceEqual(before)
            )
                continue;
            if (after is null || !IsLockFile(after))
                throw new InvalidDataException($"Restore deleted or invalidated {relative}.");

            if (recordWrite is null)
            {
                rollbacks ??= [];
                rollbacks.Add(
                    before is null ? WorkspaceEdit.Delete(path, after) : WorkspaceEdit.Replace(path, after, before)
                );
            }
            else
            {
                // Dependency resolution owns the lockfile update: record the already-on-disk transition directly.
                recordWrite(path, before, after);
            }
        }

        // Analysis restores have no edit owner: roll back NuGet's lockfile writes so the workspace stays untouched.
        if (rollbacks is { Count: > 0 })
            UpgradeWorkspace.ApplyDirect(rollbacks);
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
