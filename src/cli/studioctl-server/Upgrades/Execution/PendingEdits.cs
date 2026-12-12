namespace Altinn.Studio.StudioctlServer.Upgrades;

/// <summary>
/// One rule sees a stable input revision. Its proposed edits are checked together before any
/// file changes, and discarded if it fails, is cancelled or cannot complete its analysis.
/// </summary>
internal sealed class PendingEdits
{
    private readonly List<DocumentEdit> _edits = [];
    private readonly List<string> _retired = [];

    internal CandidateWriter Collector => new(_edits.AddRange, _retired.Add);

    internal MigrationResult Complete(MigrationResult result) => result.WithEdits(_edits);

    internal void RetireDirectories(string root, CandidateWriter writer, IReadOnlyList<string> ifEmpty)
    {
        string Resolve(string folder) =>
            SafePath.Resolve(root, Path.GetRelativePath(root, folder).Replace(Path.DirectorySeparatorChar, '/'));

        foreach (var folder in _retired)
            writer.RetireDirectory(Resolve(folder));

        foreach (var folder in ifEmpty)
        {
            var path = Resolve(folder);
            if (Directory.Exists(path) && !Directory.EnumerateFileSystemEntries(path).Any())
                writer.RetireDirectory(path);
        }
    }
}
