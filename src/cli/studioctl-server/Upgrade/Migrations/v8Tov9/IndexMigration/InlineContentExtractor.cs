using System.Text;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.Upgrade.v8Tov9.IndexMigration;

internal sealed record InlineExtraction(WorkspaceEdit.WriteFile Edit, string RelativePath);

/// <summary>Proposes new asset files without writing anything before the whole index has been checked.</summary>
internal sealed class InlineContentExtractor(string projectFolder, CategorizationResult result)
{
    public IReadOnlyList<InlineExtraction> Styles() => Extract(result.InlineStyles, "custom-css", "styles", ".css");

    public IReadOnlyList<InlineExtraction> Scripts() => Extract(result.InlineScripts, "custom-js", "script", ".js");

    private List<InlineExtraction> Extract(List<InlineBlock> blocks, string folder, string name, string extension)
    {
        var directory = Path.GetFullPath(Path.Combine(projectFolder, AppPaths.WebRoot, folder));
        var edits = new List<InlineExtraction>(blocks.Count);
        for (var i = 0; i < blocks.Count; i++)
        {
            var stem = blocks.Count == 1 ? name : $"{name}-{i}";
            var bytes = Encoding.UTF8.GetBytes(blocks[i].Content);
            if (Destination(directory, stem, extension, bytes) is { } path)
            {
                edits.Add(
                    new InlineExtraction(
                        WorkspaceEdit.Create(path, bytes),
                        UpgradeEvidence.Relative(projectFolder, path)
                    )
                );
            }
        }
        return edits;
    }

    private static string? Destination(string directory, string stem, string extension, byte[] bytes)
    {
        var path = Path.Combine(directory, stem + extension);
        var suffix = 1;
        while (File.Exists(path) || Directory.Exists(path))
        {
            // An interrupted application may have installed this asset before retiring the index.
            if (File.Exists(path) && File.ReadAllBytes(path).AsSpan().SequenceEqual(bytes))
                return null;
            path = Path.Combine(directory, $"{stem}-{suffix}{extension}");
            suffix++;
        }
        return path;
    }
}
