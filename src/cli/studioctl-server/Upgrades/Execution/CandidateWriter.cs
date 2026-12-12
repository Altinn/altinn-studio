using System.Text;

namespace Altinn.Studio.StudioctlServer.Upgrades;

/// <summary>
/// The adapter for rules that still operate on files. The upgrade supplies a writer bound to a
/// rule and a private candidate. A standalone transformation can use a writer without a journal.
/// </summary>
internal readonly struct CandidateWriter(Action<IReadOnlyList<DocumentEdit>>? publish)
{
    public void Apply(IReadOnlyList<DocumentEdit> edits) => (publish ?? DocumentEdit.ApplyAll)(edits);

    public void Write(string path, byte[] content) =>
        Apply([new DocumentEdit(path, File.Exists(path) ? File.ReadAllBytes(path) : null, content)]);

    public void Write(string path, string text) => Write(path, Encoding.UTF8.GetBytes(text));

    public void WriteLines(string path, string[] lines) =>
        Write(path, string.Concat(lines.Select(line => line + Environment.NewLine)));

    public void Delete(string path)
    {
        if (File.Exists(path))
            Apply([new DocumentEdit(path, File.ReadAllBytes(path), null)]);
    }

    public void DeleteDirectory(string path)
    {
        var removals = Directory
            .EnumerateFiles(path, "*", SearchOption.AllDirectories)
            .Select(file => new DocumentEdit(file, File.ReadAllBytes(file), null))
            .ToArray();
        Apply(removals);
        foreach (
            var child in Directory
                .EnumerateDirectories(path, "*", SearchOption.AllDirectories)
                .OrderByDescending(p => p.Length)
        )
            Directory.Delete(child);
        Directory.Delete(path);
    }
}
