using System.Text.RegularExpressions;
using Altinn.Studio.AppDist;
using Altinn.Studio.Cli.Upgrade.Forms;
using Altinn.Studio.Common.Domain;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.Upgrade.V8ToV9;

/// <summary>
/// Points the root <c>$schema</c> of every JSON file under <c>App/</c> from <c>altinncdn.no</c> to <c>app-dist</c>, at
/// the target <c>Altinn.App</c> package version, for every schema <c>app-dist</c> publishes. Others, such as prefill,
/// stay on <c>altinncdn.no</c>.
/// </summary>
internal sealed partial class SchemaRefs(bool usePackageVersion = true) : IMigration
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

    [GeneratedRegex(
        @"^https://altinncdn\.no/(?<toolkit>toolkits/altinn-app-frontend/[^/]+/)?(?<schema>schemas/json/.+)$",
        RegexOptions.CultureInvariant,
        matchTimeoutMilliseconds: 1000
    )]
    private static partial Regex AltinnCdnSchemaUrl();

    public string Id => "app.schemaRefs";
    public string Name => "Schema references";
    public string CleanMessage => "No altinncdn.no schema references to update";

    public static string AppDistUrl(string version) => $"https://altinn.studio/designer/app-dist/{version}";

    public void Define(MigrationBuilder migration)
    {
        var jsonFiles = migration.Edits(FormsAppFiles.AppJsonFiles);
        var packages = usePackageVersion ? migration.Needs(V9Packages.Value) : null;

        migration.Runs(run =>
        {
            var target =
                packages is not null && run.Get(packages)?.Published is { } published
                    ? V9Packages.Target(published)
                    : null;
            if (target is null)
            {
                run.Report(
                    Finding.Warning(
                        "schema.noVersion",
                        "Kept schema references: no Altinn.App package version was set in this run. Point any $schema still "
                            + "on altinncdn.no at https://altinn.studio/designer/app-dist/<version>/schemas/json/... manually."
                    )
                );
                return;
            }

            var version = target.ToString();
            var updated = new List<Evidence>();
            var warnings = new List<Finding>();

            foreach (var file in run.Open(jsonFiles))
            {
                run.Token.ThrowIfCancellationRequested();
                if (IsBuildOutput(file.Path) || !JsonSchemaDocument.MentionsSchemaPath(file.Bytes.Span))
                    continue;

                if (!JsonSchemaDocument.TryParse(file.Bytes.Span, out var document, out var error))
                {
                    if (error is AppFileError.NotAnObject)
                        continue;

                    var (message, line) = error switch
                    {
                        AppFileError.NotJson { Position: var pos, ParserMessage: var msg } => (msg, pos.Line),
                        _ => ("not valid UTF-8", 0),
                    };
                    warnings.Add(
                        Finding.Warning(
                            "schema.unreadable",
                            $"Could not read {file.Path} ({message}); left its $schema unchanged.",
                            [new Evidence(file.Path, line, "$schema")]
                        )
                    );
                    continue;
                }

                if (
                    document.Schema is null
                    || AltinnCdnSchemaUrl().Match(document.Schema) is not { Success: true } match
                )
                    continue;

                var schemaPath = match.Groups["schema"].Value;
                if (!_publishedSchemas.Contains(schemaPath))
                {
                    // Unversioned schemas outside the app frontend (prefill, test users) stay on altinncdn.no.
                    if (match.Groups["toolkit"].Success)
                    {
                        warnings.Add(
                            Finding.Warning(
                                "schema.unpublished",
                                $"Left $schema {document.Schema} unchanged in {file.Path}: app-dist {version} does not publish it.",
                                [new Evidence(file.Path, 0, "$schema")]
                            )
                        );
                    }

                    continue;
                }

                var edit = document.Edit();
                new JsonSchemaWriter(edit).SetSchema($"{AppDistUrl(version)}/{schemaPath}");
                file.Replace(edit.ToContent().Encode());
                updated.Add(new Evidence(file.Path, 0, document.Schema));
            }

            if (updated.Count > 0)
            {
                run.Report(
                    Finding.Changed(
                        "schema.updated",
                        $"Updated {updated.Count} schema reference(s) to {AppDistUrl(version)}",
                        [.. updated]
                    )
                );
            }

            foreach (var warning in warnings)
                run.Report(warning);
        });
    }

    private static bool IsBuildOutput(AppPath path)
    {
        var value = path.Value;
        return value.StartsWith($"{AppPaths.App}/bin/", StringComparison.OrdinalIgnoreCase)
            || value.StartsWith($"{AppPaths.App}/obj/", StringComparison.OrdinalIgnoreCase);
    }
}
