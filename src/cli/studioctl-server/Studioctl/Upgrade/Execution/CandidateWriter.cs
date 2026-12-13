using System.Text;

namespace Altinn.Studio.Cli.Upgrade;

/// <summary>Installs intermediate revisions for tools that must observe them on disk.</summary>
internal sealed class CandidateWriter(Action<IReadOnlyList<DocumentEdit>> publish)
{
    public void Apply(IReadOnlyList<DocumentEdit> edits) => publish(edits);

    public void Write(string path, byte[] content) =>
        Apply([new DocumentEdit(path, File.Exists(path) ? File.ReadAllBytes(path) : null, content)]);

    public void Write(string path, string text) => Write(path, Encoding.UTF8.GetBytes(text));

    public void Delete(string path)
    {
        if (File.Exists(path))
            Apply([new DocumentEdit(path, File.ReadAllBytes(path), null)]);
    }
}
