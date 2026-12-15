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

    public static async Task<MigrationResult> Plan(UpgradeApp app, CancellationToken token = default)
    {
        var textsDirectory = AppTextResources.ResolveTextsDirectory(app);
        if (textsDirectory is null)
            return NoOverrides();

        var findings = new List<UpgradeFinding>();
        var edits = new List<WorkspaceEdit>();
        foreach (
            var resourcePath in app.EnumerateFiles(textsDirectory, AppPaths.TextResourceFilePattern, recursive: false)
        )
        {
            if (await app.Read(resourcePath, token) is not { } resourceFile)
                continue;

            var path = app.EvidencePath(resourceFile.Path);
            var fileName = resourceFile.Path.FileName;
            var site = UpgradeEvidence.File(path, symbol: RequiredLabelKey);
            if (!resourceFile.TryDecodeUtf8(out var decoded))
                throw new InvalidDataException($"Save {path.Value} as UTF-8 before upgrading.");
            JsonNode? root;
            try
            {
                root = JsonNode.Parse(
                    decoded.Text,
                    new JsonNodeOptions { PropertyNameCaseInsensitive = false },
                    new JsonDocumentOptions
                    {
                        CommentHandling = JsonCommentHandling.Skip,
                        AllowTrailingCommas = true,
                        AllowDuplicateProperties = false,
                    }
                );
            }
            catch (JsonException exception)
            {
                findings.Add(
                    UpgradeFinding.Warning(
                        "layouts.textInvalid",
                        $"{fileName}: left untouched because it is not valid JSON ({exception.Message}).",
                        [UpgradeEvidence.File(path, exception.LineNumber is { } line ? checked((int)line + 1) : 0)]
                    )
                );
                continue;
            }

            if (root is not JsonObject rootObject)
                continue;

            if (!TryGetUniqueProperty(rootObject, "resources", out var resourcesNode))
            {
                findings.Add(
                    UpgradeFinding.Warning(
                        "layouts.textInvalid",
                        $"{fileName}: left untouched because it repeats the 'resources' property with different casing.",
                        [UpgradeEvidence.File(path)]
                    )
                );
                continue;
            }

            if (resourcesNode is not JsonArray resources)
                continue;

            string? duplicateProperty = null;
            var labelOverrides = new List<(JsonObject Entry, string? Value)>();
            foreach (var entry in resources.OfType<JsonObject>())
            {
                if (!TryGetUniqueProperty(entry, "id", out var idNode))
                {
                    duplicateProperty = "id";
                    break;
                }
                if (idNode is JsonValue idValue && idValue.TryGetValue<string>(out var id) && id == RequiredLabelKey)
                {
                    if (!TryGetUniqueProperty(entry, "value", out var valueNode))
                    {
                        duplicateProperty = "value";
                        break;
                    }
                    var value =
                        valueNode is JsonValue textNode && textNode.TryGetValue<string>(out var text) ? text : null;
                    labelOverrides.Add((entry, value));
                }
            }
            if (duplicateProperty is not null)
            {
                findings.Add(
                    UpgradeFinding.Warning(
                        "layouts.textInvalid",
                        $"{fileName}: left untouched because a resource entry repeats the '{duplicateProperty}' property with different casing.",
                        [UpgradeEvidence.File(path)]
                    )
                );
                continue;
            }
            if (labelOverrides.Count == 0)
                continue;

            // Comments never make it into the node tree, so rewriting the file from it would delete them.
            if (ContainsComments(decoded.Text))
            {
                findings.Add(
                    UpgradeFinding.Warning(
                        "layouts.textComments",
                        $"{fileName}: left untouched because it has comments, which a rewrite would delete. Remove the "
                            + $"'{RequiredLabelKey}' override by hand.",
                        [site]
                    )
                );
                continue;
            }

            foreach (var (entry, value) in labelOverrides)
            {
                resources.Remove(entry);
                findings.Add(
                    UpgradeFinding.Warning(
                        "layouts.requiredLabelsRemoved",
                        $"{fileName}: removed the override '{value}' of '{RequiredLabelKey}', so required fields show "
                            + "the default text in their tag.",
                        [site]
                    )
                );
            }

            edits.Add(
                AppFile.ReplaceJson(resourceFile.Path, root.ToJsonString(_jsonOptions), decoded.Text, decoded.HadBom)
            );
        }

        return findings.Count == 0 ? NoOverrides() : new MigrationResult(findings, edits);

        static MigrationResult NoOverrides() =>
            new(
                findings: [UpgradeFinding.Skip("layouts.noRequiredLabels", $"No overrides of {RequiredLabelKey} found")]
            );
    }

    private static bool TryGetUniqueProperty(JsonObject obj, string name, out JsonNode? value)
    {
        value = null;
        var found = false;
        foreach (var (key, node) in obj)
        {
            if (!key.Equals(name, StringComparison.OrdinalIgnoreCase))
                continue;
            if (found)
            {
                value = null;
                return false;
            }
            found = true;
            value = node;
        }
        return true;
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
