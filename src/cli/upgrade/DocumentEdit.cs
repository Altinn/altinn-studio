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
        }
        foreach (var edit in edits.OrderBy(e => e.Proposed is null))
        {
            if (edit.Proposed is null)
                File.Delete(edit.Path);
            else
            {
                Directory.CreateDirectory(
                    System.IO.Path.GetDirectoryName(edit.Path) ?? throw new InvalidDataException()
                );
                using var output = new FileStream(
                    edit.Path,
                    edit.Expected is null ? FileMode.CreateNew : FileMode.Create,
                    FileAccess.Write
                );
                output.Write(edit.Proposed);
            }
            edit.Check(edit.Proposed);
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
