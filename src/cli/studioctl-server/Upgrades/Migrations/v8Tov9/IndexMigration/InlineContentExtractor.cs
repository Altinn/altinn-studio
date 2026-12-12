using System.Text;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.StudioctlServer.Upgrades.Migrations.v8Tov9.IndexMigration;

/// <summary>Proposes new asset files without writing anything before the whole index has been checked.</summary>
internal sealed class InlineContentExtractor(string projectFolder, CategorizationResult result)
{
    public IReadOnlyList<DocumentEdit> Styles() =>
        Extract(CustomizationType.InlineStylesheet, "custom-css", "styles", ".css");

    public IReadOnlyList<DocumentEdit> Scripts() =>
        Extract(CustomizationType.InlineScript, "custom-js", "script", ".js");

    private List<DocumentEdit> Extract(CustomizationType type, string folder, string name, string extension)
    {
        var content = result
            .KnownCustomizations.Where(c => c.CustomizationType == type)
            .Select(c => c.ExtractionHint)
            .ToArray();
        var directory = Path.Combine(projectFolder, AppPaths.WebRoot, folder);
        var edits = new List<DocumentEdit>(content.Length);
        for (var i = 0; i < content.Length; i++)
        {
            var stem = content.Length == 1 ? name : $"{name}-{i}";
            var bytes = Encoding.UTF8.GetBytes(content[i]);
            if (Destination(directory, stem, extension, bytes) is { } path)
                edits.Add(new DocumentEdit(path, null, bytes));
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
