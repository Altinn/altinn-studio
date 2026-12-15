using Altinn.Studio.Common.Domain.App;
using Altinn.Studio.Common.Serialization;

namespace Altinn.Studio.Cli.Upgrade.v8Tov9;

internal abstract record TextResourceFile
{
    internal sealed record Readable(AppPath Path, byte[] Source, FormsTextResources Document) : TextResourceFile;

    internal sealed record Unreadable(UpgradeFinding Problem) : TextResourceFile;
}

/// <summary>Finds and reads the app's text resources for both JSON edits and C# lookups.</summary>
internal static class AppTextResources
{
    public static AppPath? ResolveTextsDirectory(UpgradeApp app)
    {
        var texts = app.InApp(AppPaths.ProjectRelative(AppPaths.Texts));
        return app.DirectoryExists(texts) ? texts : null;
    }

    internal static async Task<TextResourceFile> Read(UpgradeApp app, AppPath path, CancellationToken token)
    {
        var evidencePath = app.EvidencePath(path);
        var displayFile = app.DisplayPath(path);
        TextResourceFile.Unreadable Problem(string code, string message, int line = 0) =>
            new(UpgradeFinding.Manual(code, message, [UpgradeEvidence.File(evidencePath, line)]));

        try
        {
            if (await app.Read(path, token) is not { } file)
                return Problem(
                    "texts.unreadable",
                    $"Could not read {displayFile}. Check the file and rerun the upgrade."
                );

            var source = file.Bytes.ToArray();
            if (!file.TryDecodeUtf8(out var decoded))
                return Problem("texts.invalidEncoding", $"Save {displayFile} as UTF-8 and rerun the upgrade.");

            var document = FormsTextResources.Parse(decoded.Text, out var error);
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
            return new TextResourceFile.Readable(file.Path, source, document);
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
    public static async Task<IReadOnlySet<string>?> ReadIds(UpgradeApp app, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        var ids = new HashSet<string>(StringComparer.Ordinal);
        var texts = ResolveTextsDirectory(app);
        if (texts is null)
            return ids;

        foreach (var file in app.EnumerateFiles(texts, AppPaths.TextResourceFilePattern, recursive: false))
        {
            if (await Read(app, file, token) is not TextResourceFile.Readable input)
                return null;
            foreach (var id in input.Document.Ids)
                ids.Add(id.Value);
        }
        return ids;
    }
}
