using System.Text;

namespace Altinn.Studio.StudioctlServer.Upgrades;

/// <summary>
/// File transformations propose changes through this adapter. The pipeline collects them until
/// the rule succeeds. Standalone transformations apply their edits immediately.
/// </summary>
internal readonly struct CandidateWriter(Action<IReadOnlyList<DocumentEdit>>? publish, Action<string>? retire = null)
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
        RetireDirectory(path);
    }

    public void RetireDirectory(string path)
    {
        if (retire is not null)
            retire(path);
        else
            RemoveEmptyDirectories(path);
    }

    // A concurrent addition or an unowned file must survive cleanup.
    internal static void RemoveEmptyDirectories(string path, Action<string>? removed = null)
    {
        if (!Directory.Exists(path) || new DirectoryInfo(path).LinkTarget is not null)
            return;
        foreach (var child in Directory.EnumerateDirectories(path))
            RemoveEmptyDirectories(child, removed);
        if (Directory.EnumerateFileSystemEntries(path).Any())
            return;
        Directory.Delete(path);
        removed?.Invoke(path);
    }
}
