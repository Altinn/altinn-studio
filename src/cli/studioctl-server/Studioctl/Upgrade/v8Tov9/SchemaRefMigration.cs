using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Altinn.Studio.AppDist;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.Upgrade.v8Tov9;

/// <summary>
/// Points the <c>$schema</c> of every JSON file in the app from altinncdn.no to app-dist, at the Altinn.App
/// package version, for every schema app-dist publishes. Others, such as prefill, stay on altinncdn.no.
/// The URL alone decides the rewrite, so a file's location does not matter.
/// </summary>
internal static partial class SchemaRefMigration
{
    private static readonly HashSet<string> _publishedSchemas = new(StringComparer.Ordinal)
    {
        JsonSchemaPaths.ApplicationMetadata,
        JsonSchemaPaths.NumberFormat,
        JsonSchemaPaths.Expression,
        JsonSchemaPaths.Footer,
        JsonSchemaPaths.Layout,
        JsonSchemaPaths.LayoutSettings,
        JsonSchemaPaths.TextResources,
        JsonSchemaPaths.Validation,
    };

    private static readonly JsonReaderOptions _readerOptions = new()
    {
        CommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    [GeneratedRegex(
        @"^https://altinncdn\.no/(?<toolkit>toolkits/altinn-app-frontend/[^/]+/)?(?<schema>schemas/json/.+)$"
    )]
    private static partial Regex AltinnCdnSchemaUrl();

    internal static UpgradeFinding NoTargetVersion() =>
        UpgradeFinding.Warning(
            "schema.noVersion",
            "Kept schema references: no Altinn.App package version was set in this run. Point any $schema still "
                + "on altinncdn.no at https://altinn.studio/designer/app-dist/<version>/schemas/json/... manually."
        );

    internal static async Task<MigrationResult> Plan(string projectFolder, RestoredApi? api, CancellationToken token)
    {
        if (api is null)
            return new MigrationResult(findings: [NoTargetVersion()]);

        var version = api.Version.Value;
        var findings = new List<UpgradeFinding>();
        var edits = new List<WorkspaceEdit>();
        var updated = new List<UpgradeEvidence>();
        var appFolder = Path.Combine(projectFolder, AppPaths.App);
        foreach (var file in JsonFiles(appFolder))
        {
            // An unrelated broken file is not a failed schema migration.
            var json = await File.ReadAllBytesAsync(file, token);
            if (json.AsSpan().IndexOf("/schemas/json/"u8) < 0)
                continue;

            var path = UpgradeEvidence.Relative(projectFolder, file);
            SchemaValue? schema;
            try
            {
                schema = FindSchema(json);
            }
            catch (JsonException ex)
            {
                findings.Add(
                    UpgradeFinding.Warning(
                        "schema.unreadable",
                        $"Could not read {AppPaths.ProjectRelative(path)} ({ex.Message}); left its $schema unchanged.",
                        [UpgradeEvidence.File(path, ex.LineNumber is { } line ? checked((int)line + 1) : 0, "$schema")]
                    )
                );
                continue;
            }

            if (schema is null || AltinnCdnSchemaUrl().Match(schema.Url) is not { Success: true } match)
                continue;

            var schemaPath = match.Groups["schema"].Value;
            var site = new UpgradeEvidence(path, 0, "$schema");
            if (!_publishedSchemas.Contains(schemaPath))
            {
                // Unversioned schemas outside the app frontend (prefill, test users) stay on altinncdn.no.
                if (match.Groups["toolkit"].Success)
                    findings.Add(
                        UpgradeFinding.Warning(
                            "schema.unpublished",
                            $"Left $schema {schema.Url} unchanged in {AppPaths.ProjectRelative(path)}: app-dist {version} does not publish it.",
                            [site]
                        )
                    );
                continue;
            }

            var replacement = JsonSerializer.SerializeToUtf8Bytes($"{AppDistUrl(version)}/{schemaPath}");
            edits.Add(
                WorkspaceEdit.Replace(
                    file,
                    json,
                    [.. json.AsSpan(0, schema.Start), .. replacement, .. json.AsSpan(schema.Start + schema.Length)]
                )
            );
            updated.Add(site with { Symbol = schema.Url });
        }

        if (updated.Count > 0)
            findings.Insert(
                0,
                UpgradeFinding.Changed(
                    "schema.updated",
                    $"Updated {updated.Count} schema reference(s) to {AppDistUrl(version)}",
                    updated
                )
            );
        else if (findings.Count == 0)
            findings.Add(UpgradeFinding.Skip("schema.current", "No altinncdn.no schema references to update"));

        return new MigrationResult(findings: findings, edits: edits);
    }

    public static string AppDistUrl(string version) => $"https://altinn.studio/designer/app-dist/{version}";

    /// <summary>Every JSON file under the app folder except build output, in a stable order.</summary>
    private static IEnumerable<string> JsonFiles(string appFolder) =>
        Directory
            .EnumerateFiles(appFolder, "*.json", SearchOption.AllDirectories)
            .Where(file => !BuildOutputPaths.IsBuildOutput(Path.GetRelativePath(appFolder, file)))
            .Order(StringComparer.Ordinal);

    /// <summary>
    /// Finds the string value of the root object's <c>$schema</c> property, with the byte range of the quoted
    /// value as written, escapes included.
    /// </summary>
    private static SchemaValue? FindSchema(byte[] json)
    {
        var bomLength = json.AsSpan().StartsWith(Encoding.UTF8.Preamble) ? Encoding.UTF8.Preamble.Length : 0;
        var reader = new Utf8JsonReader(json.AsSpan(bomLength), _readerOptions);
        while (reader.Read())
        {
            if (
                reader.TokenType != JsonTokenType.PropertyName
                || reader.CurrentDepth != 1
                || !reader.ValueTextEquals("$schema"u8)
            )
                continue;

            return reader.Read() && reader.TokenType == JsonTokenType.String && reader.GetString() is { } url
                ? new SchemaValue(url, bomLength + (int)reader.TokenStartIndex, reader.ValueSpan.Length + 2)
                : null;
        }

        return null;
    }

    private sealed record SchemaValue(string Url, int Start, int Length);
}
