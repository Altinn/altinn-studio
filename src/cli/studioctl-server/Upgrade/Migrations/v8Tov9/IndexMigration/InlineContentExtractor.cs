using System.Text;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.Upgrade.v8Tov9.IndexMigration;

internal sealed record InlineExtraction(WorkspaceEdit.WriteFile Edit, AppPath RelativePath);

/// <summary>Proposes new asset files without writing anything before the whole index has been checked.</summary>
internal sealed class InlineContentExtractor(UpgradeApp app, CategorizationResult result)
{
    public IReadOnlyList<InlineExtraction> Styles() => Extract(result.InlineStyles, "custom-css", "styles", ".css");

    public IReadOnlyList<InlineExtraction> Scripts() => Extract(result.InlineScripts, "custom-js", "script", ".js");

    private List<InlineExtraction> Extract(List<InlineBlock> blocks, string folder, string name, string extension)
    {
        var directory = app.InApp("wwwroot").Combine(folder);
        var edits = new List<InlineExtraction>(blocks.Count);
        for (var i = 0; i < blocks.Count; i++)
        {
            var stem = blocks.Count == 1 ? name : $"{name}-{i}";
            var bytes = Encoding.UTF8.GetBytes(blocks[i].Content);
            if (Destination(directory, stem, extension, bytes) is { } path)
            {
                edits.Add(new InlineExtraction(app.Create(path, bytes), app.EvidencePath(path)));
            }
        }
        return edits;
    }

    private AppPath? Destination(AppPath directory, string stem, string extension, byte[] bytes)
    {
        var path = directory.Combine(stem + extension);
        var suffix = 1;
        while (app.Exists(path) || app.DirectoryExists(path))
        {
            // An interrupted application may have installed this asset before retiring the index.
            if (app.Read(path) is { } existing && existing.Bytes.Span.SequenceEqual(bytes))
                return null;
            path = directory.Combine($"{stem}-{suffix}{extension}");
            suffix++;
        }
        return path;
    }
}
