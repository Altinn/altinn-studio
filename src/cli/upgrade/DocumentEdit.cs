namespace Altinn.Studio.Cli.Upgrade;

/// <summary>
/// An edit relative to the document the rule actually read. Absence differs from an empty file.
/// A batch describes a single transition, with at most one proposal for each destination.
/// </summary>
internal sealed record DocumentEdit(string Path, byte[]? Expected, byte[]? Proposed)
{
    public static void ApplyAll(IReadOnlyList<DocumentEdit> edits)
    {
        var paths = new HashSet<string>(
            OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal
        );
        foreach (var edit in edits)
        {
            if (!paths.Add(System.IO.Path.GetFullPath(edit.Path)))
                throw new InvalidDataException($"Multiple edits target {edit.Path} in the same operation.");
            edit.Check(edit.Expected);
            EnsureWritable(edit.Path);
        }
        foreach (var edit in edits.OrderBy(e => e.Proposed is null))
        {
            if (edit.Proposed is null)
            {
                edit.Check(edit.Expected);
                EnsureWritable(edit.Path);
                File.Delete(edit.Path);
            }
            else
                edit.Install(edit.Proposed);
            edit.Check(edit.Proposed);
        }
    }

    // A rename on Unix can replace a read-only file in a writable directory.
    internal static void EnsureWritable(string path)
    {
        if (File.Exists(path) && (File.GetAttributes(path) & FileAttributes.ReadOnly) != 0)
            throw new UnauthorizedAccessException($"Cannot replace the read-only file {path}.");
    }

    private void Install(byte[] proposed)
    {
        var directory = Directory.CreateDirectory(
            System.IO.Path.GetDirectoryName(Path) ?? throw new InvalidDataException()
        );
        var temporary = System.IO.Path.Combine(directory.FullName, System.IO.Path.GetRandomFileName());
        try
        {
            File.WriteAllBytes(temporary, proposed);
            Check(Expected);
            EnsureWritable(Path);
            if (!OperatingSystem.IsWindows() && Expected is not null)
                File.SetUnixFileMode(temporary, File.GetUnixFileMode(Path));
            File.Move(temporary, Path, overwrite: Expected is not null);
        }
        finally
        {
            File.Delete(temporary);
        }
    }

    private void Check(byte[]? content)
    {
        if (
            Directory.Exists(Path)
            || (
                content is null
                    ? File.Exists(Path)
                    : !File.Exists(Path) || !File.ReadAllBytes(Path).AsSpan().SequenceEqual(content)
            )
        )
            throw new IOException($"Content differs from the planned revision of {Path}.");
    }
}
