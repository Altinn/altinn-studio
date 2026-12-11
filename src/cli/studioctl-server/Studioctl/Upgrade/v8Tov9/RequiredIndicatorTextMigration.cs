using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using Altinn.Studio.Cli.Upgrade.JsonWhitespaceRestoration;

namespace Altinn.Studio.Cli.Upgrade.v8Tov9;

internal sealed record RequiredIndicatorTextMigrationResult(
    int FilesChanged,
    int LabelOverridesRemoved,
    IReadOnlyList<string> Warnings
);

/// <summary>
/// Removes app overrides of <c>form_filler.required_label</c>. In v8, apps overrode it to replace the asterisk with a
/// more explicit text, such as "(må fylles ut)". v9 shows such a text by default, in a tag after the label, so the
/// override is no longer needed. Overrides of <c>form_filler.required_description</c> stay, because the asterisk
/// style shows that text in its banner.
/// </summary>
internal static class RequiredIndicatorTextMigration
{
    private const string RequiredLabelKey = "form_filler.required_label";

    private static readonly JsonSerializerOptions _jsonOptions = new()
    {
        WriteIndented = true,
        // Keep "æøå" as they are instead of escaping every non-ASCII character in the file.
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public static async Task<RequiredIndicatorTextMigrationResult> Migrate(string projectFolder)
    {
        var textsDirectory = AppTextResources.ResolveTextsDirectory(projectFolder);
        if (textsDirectory is null)
            return new RequiredIndicatorTextMigrationResult(0, 0, []);

        var warnings = new List<string>();
        var changedFiles = new List<string>();
        var labelOverridesRemoved = 0;

        foreach (var resourceFile in Directory.EnumerateFiles(textsDirectory, "resource.*.json"))
        {
            var fileName = Path.GetFileName(resourceFile);
            var decoded = Utf8TextFile.Decode(await File.ReadAllBytesAsync(resourceFile));
            JsonNode? root;
            try
            {
                root = JsonNode.Parse(
                    decoded.Text,
                    new JsonNodeOptions { PropertyNameCaseInsensitive = false },
                    new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true }
                );
            }
            catch (JsonException exception)
            {
                warnings.Add($"{fileName}: left untouched because it is not valid JSON ({exception.Message}).");
                continue;
            }

            if (root?["resources"] is not JsonArray resources)
                continue;

            var labelOverrides = resources
                .OfType<JsonObject>()
                .Where(entry =>
                    entry["id"] is JsonValue idNode && idNode.TryGetValue<string>(out var id) && id == RequiredLabelKey
                )
                .ToList();
            if (labelOverrides.Count == 0)
                continue;

            // Comments never make it into the node tree, so rewriting the file from it would delete them.
            if (ContainsComments(decoded.Text))
            {
                warnings.Add(
                    $"{fileName}: left untouched because it has comments, which a rewrite would delete. Remove the "
                        + $"'{RequiredLabelKey}' override by hand."
                );
                continue;
            }

            foreach (var entry in labelOverrides)
            {
                resources.Remove(entry);
                var value =
                    entry["value"] is JsonValue valueNode && valueNode.TryGetValue<string>(out var v) ? v : null;
                warnings.Add(
                    $"{fileName}: removed the override '{value}' of '{RequiredLabelKey}', so required fields show "
                        + "the default text in their tag."
                );
            }

            var hadTrailingNewline = decoded.Text.EndsWith('\n');
            var updated = root.ToJsonString(_jsonOptions);
            if (hadTrailingNewline)
                updated += Environment.NewLine;

            await Utf8TextFile.Write(resourceFile, updated, decoded.HadBom);
            changedFiles.Add(resourceFile);
            labelOverridesRemoved += labelOverrides.Count;
        }

        if (changedFiles.Count > 0)
        {
            try
            {
                new WhitespaceRestorationProcessor(textsDirectory).RestoreWhitespaceOnlyChanges(changedFiles);
            }
            catch
            {
                // Formatting restoration is best-effort, for example when upgrading outside a Git repository.
            }
        }

        return new RequiredIndicatorTextMigrationResult(changedFiles.Count, labelOverridesRemoved, warnings);
    }

    /// <summary>
    /// Whether <paramref name="text"/> holds a JSON comment. Uses the reader rather than a text search so
    /// that "//" inside a string value - a URL, say - is not mistaken for one.
    /// </summary>
    private static bool ContainsComments(string text)
    {
        var reader = new Utf8JsonReader(
            Encoding.UTF8.GetBytes(text),
            new JsonReaderOptions { CommentHandling = JsonCommentHandling.Allow, AllowTrailingCommas = true }
        );

        try
        {
            while (reader.Read())
            {
                if (reader.TokenType == JsonTokenType.Comment)
                    return true;
            }
        }
        catch (JsonException)
        {
            return true;
        }

        return false;
    }
}
