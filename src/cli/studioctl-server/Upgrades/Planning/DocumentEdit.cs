namespace Altinn.Studio.StudioctlServer.Upgrades;

/// <summary>
/// An edit relative to the document the rule actually read. Absence differs from an empty file.
/// A batch describes a single transition, with at most one proposal for each destination.
/// </summary>
internal sealed record DocumentEdit(string Path, byte[]? Expected, byte[]? Proposed)
{
    // After a rule proves its change, later rules may still edit the same file. Register
    // the specific property they must preserve, without freezing unrelated document content.
    internal Func<ReadOnlySpan<byte>, bool>? AcceptsLaterRevision { get; init; }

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
            FileInstallation.EnsureWritable(edit.Path);
        }
        foreach (var edit in edits.OrderBy(e => e.Proposed is null))
        {
            if (edit.Proposed is null)
            {
                edit.Check(edit.Expected);
                FileInstallation.EnsureWritable(edit.Path);
                File.Delete(edit.Path);
            }
            else
                FileInstallation.Install(
                    edit.Path,
                    edit.Expected is not null,
                    temporary => File.WriteAllBytes(temporary, edit.Proposed),
                    () => edit.Check(edit.Expected)
                );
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
