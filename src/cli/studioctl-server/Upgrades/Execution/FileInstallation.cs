namespace Altinn.Studio.Cli.Upgrade;

/// <summary>
/// Both candidate edits and publication to the user's checkout use the same replacement protocol.
/// Prepare a sibling file, recheck the destination, then move it into place without truncation.
/// </summary>
internal static class FileInstallation
{
    internal static void ApplyAll(IReadOnlyList<DocumentEdit> edits)
    {
        var paths = new HashSet<string>(
            OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal
        );
        foreach (var edit in edits)
        {
            if (!paths.Add(Path.GetFullPath(edit.Path)))
                throw new InvalidDataException($"Multiple edits target {edit.Path} in the same operation.");
            Check(edit.Path, edit.Expected);
            EnsureWritable(edit.Path);
        }
        foreach (var edit in edits.OrderBy(e => e.Proposed is null))
        {
            if (edit.Proposed is null)
            {
                Check(edit.Path, edit.Expected);
                EnsureWritable(edit.Path);
                File.Delete(edit.Path);
            }
            else
                Install(
                    edit.Path,
                    edit.Expected is not null,
                    temporary => File.WriteAllBytes(temporary, edit.Proposed),
                    () => Check(edit.Path, edit.Expected)
                );
            Check(edit.Path, edit.Proposed);
        }
    }

    private static void Check(string path, byte[]? content)
    {
        if (
            Directory.Exists(path)
            || (
                content is null
                    ? File.Exists(path)
                    : !File.Exists(path) || !File.ReadAllBytes(path).AsSpan().SequenceEqual(content)
            )
        )
            throw new IOException($"Content differs from the planned revision of {path}.");
    }

    // Inspect again after deleting the owned files. Never prune an unowned sibling folder.
    internal static void Retire(DirectoryRetirement folder, Action<string>? removed = null)
    {
        if (!Directory.Exists(folder.Path) || new DirectoryInfo(folder.Path).LinkTarget is not null)
            return;
        if (folder.IncludeEmptyDescendants)
            foreach (var child in Directory.EnumerateDirectories(folder.Path))
                Retire(new DirectoryRetirement(child, IncludeEmptyDescendants: true), removed);
        if (Directory.EnumerateFileSystemEntries(folder.Path).Any())
            return;
        Directory.Delete(folder.Path);
        removed?.Invoke(folder.Path);
    }

    // A rename on Unix can replace a read-only file in a writable directory.
    internal static void EnsureWritable(string path)
    {
        if (File.Exists(path) && (File.GetAttributes(path) & FileAttributes.ReadOnly) != 0)
            throw new UnauthorizedAccessException($"Cannot replace the read-only file {path}.");
    }

    internal static void Install(string path, bool replace, Action<string> prepare, Action validate)
    {
        var directory = Directory.CreateDirectory(Path.GetDirectoryName(path) ?? throw new InvalidDataException());
        var temporary = Path.Combine(directory.FullName, Path.GetRandomFileName());
        try
        {
            prepare(temporary);
            validate();
            EnsureWritable(path);
            if (!OperatingSystem.IsWindows() && replace)
                File.SetUnixFileMode(temporary, File.GetUnixFileMode(path));
            File.Move(temporary, path, overwrite: replace);
        }
        finally
        {
            File.Delete(temporary);
        }
    }
}
