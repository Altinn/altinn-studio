using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.Upgrade.v8Tov9;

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

    public static async Task<MigrationResult> Plan(string projectFolder)
    {
        var textsDirectory = AppTextResources.ResolveTextsDirectory(projectFolder);
        if (textsDirectory is null)
            return NoOverrides();

        var findings = new List<UpgradeFinding>();
        var edits = new List<DocumentEdit>();
        foreach (var resourceFile in Directory.EnumerateFiles(textsDirectory, AppPaths.TextResourceFilePattern))
        {
            var path = UpgradeEvidence.Relative(projectFolder, resourceFile);
            var site = UpgradeEvidence.File(path, symbol: RequiredLabelKey);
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
                findings.Add(
                    UpgradeFinding.Review(
                        "layouts.textInvalid",
                        LayoutJsonFailure.From(exception),
                        path,
                        [LayoutJsonFailure.Site(path, exception)]
                    )
                );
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
                findings.Add(UpgradeFinding.Review("layouts.textComments", subject: path, evidence: [site]));
                continue;
            }

            var values = new List<string?>(labelOverrides.Count);
            foreach (var entry in labelOverrides)
            {
                resources.Remove(entry);
                values.Add(entry["value"] is JsonValue value && value.TryGetValue<string>(out var text) ? text : null);
            }

            edits.Add(
                Utf8TextFile.ReplaceJson(resourceFile, root.ToJsonString(_jsonOptions), decoded.Text, decoded.HadBom)
            );
            findings.Add(
                UpgradeFinding.Changed(
                    "layouts.requiredLabelsRemoved",
                    new RequiredLabelOverrides(RequiredLabelKey, [.. values]),
                    path,
                    [site]
                ) with
                {
                    Severity = UpgradeSeverity.Review,
                }
            );
        }

        return findings.Count == 0 ? NoOverrides() : new MigrationResult(findings, edits);

        static MigrationResult NoOverrides() =>
            new(findings: [UpgradeFinding.Skip("layouts.noRequiredLabels", subject: RequiredLabelKey)]);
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
