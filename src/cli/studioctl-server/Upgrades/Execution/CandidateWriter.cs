using System.Text;

namespace Altinn.Studio.Cli.Upgrade;

/// <summary>
/// The recipient of a rule's proposed edits. Ordinary rules submit to a collector. Only SDK
/// operations that must see intermediate revisions submit directly to the change journal.
/// </summary>
internal sealed class CandidateWriter(Action<IReadOnlyList<DocumentEdit>> publish, Action<string>? retire = null)
{
    public void Apply(IReadOnlyList<DocumentEdit> edits) => publish(edits);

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

    public void RetireDirectory(string path)
    {
        if (retire is null)
            throw new InvalidOperationException("This writer cannot retire folders.");
        retire(path);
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
