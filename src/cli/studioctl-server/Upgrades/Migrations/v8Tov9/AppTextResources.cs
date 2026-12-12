using System.Text;
using Altinn.Studio.Common.Domain.App;
using Altinn.Studio.Common.Serialization;

namespace Altinn.Studio.Cli.Upgrade.v8Tov9;

internal sealed record TextResourceProblem(NanoReadErrorKind Kind, int Column) : UpgradeDetail;

internal abstract record TextResourceFile
{
    internal sealed record Readable(string Path, byte[] Source, FormsTextResources Document) : TextResourceFile;

    internal sealed record Unreadable(UpgradeFinding Problem) : TextResourceFile;
}

/// <summary>Finds and reads the app's text resources for both JSON edits and C# lookups.</summary>
internal static class AppTextResources
{
    public static string? ResolveTextsDirectory(string projectFolder)
    {
        var texts = Path.Combine(projectFolder, AppPaths.Texts);
        return Directory.Exists(texts) ? texts : null;
    }

    internal static async Task<TextResourceFile> Read(string root, string file, CancellationToken token)
    {
        var path = UpgradeEvidence.Relative(root, file);
        TextResourceFile.Unreadable Problem(string code, UpgradeDetail? detail = null, int line = 0) =>
            new(UpgradeFinding.Manual(code, detail, path, [UpgradeEvidence.File(path, line)]));

        try
        {
            var source = await File.ReadAllBytesAsync(file, token);
            var document = FormsTextResources.Parse(Utf8TextFile.Decode(source).Text, out var error);
            return document is null
                ? Problem("texts.invalidDocument", new TextResourceProblem(error.Kind, error.Column), error.Line)
                : new TextResourceFile.Readable(path, source, document);
        }
        catch (DecoderFallbackException)
        {
            return Problem("texts.invalidEncoding");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return Problem("texts.unreadable", FileFailure.From(ex));
        }
    }

    /// <summary>
    /// IDs in any language. An incomplete catalog cannot disprove the existence of a legacy ID.
    /// Renaming its use in a C# initializer would then risk selecting the wrong text.
    /// </summary>
    public static async Task<IReadOnlySet<string>?> ReadIds(string projectFolder, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        var ids = new HashSet<string>(StringComparer.Ordinal);
        var texts = ResolveTextsDirectory(projectFolder);
        if (texts is null)
            return ids;

        foreach (var file in Directory.EnumerateFiles(texts, AppPaths.TextResourceFilePattern))
        {
            if (await Read(projectFolder, file, token) is not TextResourceFile.Readable input)
                return null;
            foreach (var id in input.Document.Ids)
                ids.Add(id.Value);
        }
        return ids;
    }
}
