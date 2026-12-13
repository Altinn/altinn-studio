using System.Text;
using Altinn.Studio.Common.Domain.App;
using Altinn.Studio.Common.Serialization;

namespace Altinn.Studio.Cli.Upgrade.v8Tov9;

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
        var displayFile = Path.Join(root, path.Replace('/', Path.DirectorySeparatorChar));
        TextResourceFile.Unreadable Problem(string code, string message, int line = 0) =>
            new(UpgradeFinding.Manual(code, message, [UpgradeEvidence.File(path, line)]));

        try
        {
            var source = await File.ReadAllBytesAsync(file, token);
            var document = FormsTextResources.Parse(Utf8TextFile.Decode(source).Text, out var error);
            if (document is null)
            {
                var detail = error.Kind switch
                {
                    NanoReadErrorKind.None => "Expected an object with a resources array.",
                    NanoReadErrorKind.DuplicateKey =>
                        $"A JSON property is repeated at line {error.Line}, column {error.Column}.",
                    NanoReadErrorKind.DepthExceeded =>
                        $"The JSON nesting limit was exceeded at line {error.Line}, column {error.Column}.",
                    _ => $"Invalid JSON at line {error.Line}, column {error.Column}.",
                };
                return Problem(
                    "texts.invalidDocument",
                    $"Check {displayFile}. {detail} Rerun the upgrade after correcting it.",
                    error.Line
                );
            }
            return new TextResourceFile.Readable(path, source, document);
        }
        catch (DecoderFallbackException)
        {
            return Problem("texts.invalidEncoding", $"Save {displayFile} as UTF-8 and rerun the upgrade.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return Problem(
                "texts.unreadable",
                $"Could not read {displayFile}. {UpgradeFinding.FormatException(ex)} Check the file and rerun the upgrade."
            );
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
