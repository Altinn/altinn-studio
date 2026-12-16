using System.Text;
using Altinn.Studio.Cli.UpgradeV2.Forms;
using Altinn.Studio.Common.Domain;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.UpgradeV2.V8ToV9;

/// <summary>
/// Retires the legacy <c>App/views/Home/Index.cshtml</c> page so v9 generates the frontend HTML itself. External
/// stylesheets and scripts move to <c>App/config/assets.json</c>, and custom inline CSS and JS move to
/// <c>App/wwwroot/custom-css/</c> and <c>App/wwwroot/custom-js/</c>, which v9 loads automatically. Pages with Razor
/// directives, unexpected markup, a partial frontend asset pair, or a conflicting <c>assets.json</c> are left for
/// manual review.
/// </summary>
internal sealed class IndexCshtml : IMigration
{
    private static readonly AppPath _customCssFolder = AppPath.Parse(AppPaths.WebRoot + "/custom-css");
    private static readonly AppPath _customJsFolder = AppPath.Parse(AppPaths.WebRoot + "/custom-js");

    public string Id => "app.indexCshtml";
    public string Name => "Index.cshtml";
    public string CleanMessage => "No Index.cshtml found";

    public void Define(MigrationBuilder migration)
    {
        var index = migration.Edits(FormsAppFiles.Index);
        var assets = migration.Edits(FormsAppFiles.Assets);
        var customCss = migration.Edits(FormsAppFiles.CustomCss);
        var customJs = migration.Edits(FormsAppFiles.CustomJs);
        var metadata = migration.ReadsSource(FormsAppFiles.Metadata);
        migration.Runs(run =>
        {
            if (run.Open(index) is not [var indexFile])
                return;

            if (!TextContent.TryDecode(indexFile.Bytes.Span, out var decoded))
            {
                run.Report(
                    Review(
                        indexFile.Path,
                        "Kept Index.cshtml because it could not be read as UTF-8. Check its encoding and rerun the upgrade."
                    )
                );
                return;
            }

            var text = decoded.Value;
            var directives = IndexHtmlAnalyzer.Directives(text);
            if (directives.Count > 0)
            {
                run.Report(
                    Review(
                        indexFile.Path,
                        "Keeping Index.cshtml due to Razor directives (@if/@else, @Html., @{ } cannot be migrated "
                            + "to a static config file):"
                            + string.Concat(directives.Select(RazorContext)),
                        [.. directives.Select(d => new Evidence(indexFile.Path, d.Line)).Distinct()]
                    )
                );
                return;
            }

            var analysis = IndexHtmlAnalyzer.Analyze(text);
            if (analysis.HasUnexpectedElements)
            {
                run.Report(
                    Review(
                        indexFile.Path,
                        "Keeping Index.cshtml due to unexpected elements (please review it manually and delete it if you want the auto-generated one)"
                    )
                );
                return;
            }

            // A partial framework pair indicates a broken template. Both files may be absent.
            var hasScript = (analysis.FrameworkAssets & IndexFrameworkAssets.Scripts) != 0;
            var hasStylesheet = (analysis.FrameworkAssets & IndexFrameworkAssets.Stylesheets) != 0;
            if (hasScript != hasStylesheet)
            {
                run.Report(
                    Review(
                        indexFile.Path,
                        hasScript
                            ? "Keeping Index.cshtml: Framework JS (altinn-app-frontend.js) found but framework CSS (altinn-app-frontend.css) is missing - partial template detected"
                            : "Keeping Index.cshtml: Framework CSS (altinn-app-frontend.css) found but framework JS (altinn-app-frontend.js) is missing - partial template detected"
                    )
                );
                return;
            }

            var (org, app) = AppIdentity(run.Read(metadata));
            var generated = ReplacePlaceholders(analysis.Assets, org, app);
            if (generated.HasContent)
            {
                if (run.Open(assets) is { } existing)
                {
                    if (!new V9BrowserAssetsParser(existing.Document).Matches(generated))
                    {
                        run.Report(
                            Finding.Manual(
                                "assets.conflict",
                                $"Kept Index.cshtml and the existing {AppPaths.Assets}. Reconcile the external stylesheets and scripts in both files before removing the index.",
                                [new Evidence(indexFile.Path), new Evidence(existing.Path)]
                            )
                        );
                        return;
                    }

                    run.Report(
                        Finding.Unchanged(
                            "assets.matchingConfig",
                            "Kept the matching assets.json",
                            [new Evidence(existing.Path)]
                        )
                    );
                }
                else
                {
                    var created = run.Create(assets, FormsBrowserAssetsDocument.Empty);
                    new V9BrowserAssetsWriter(created.Edit).SetAssets(generated);
                    run.Report(
                        Finding.Changed(
                            "assets.generatedConfig",
                            $"Generated assets.json with {generated.Stylesheets.Count + generated.Scripts.Count} external URL(s)",
                            [new Evidence(created.Path)]
                        )
                    );
                }
            }

            ExtractInline(
                run,
                customCss,
                _customCssFolder,
                "styles",
                ".css",
                "assets.extractedStyles",
                "CSS",
                analysis.InlineStyles
            );
            ExtractInline(
                run,
                customJs,
                _customJsFolder,
                "script",
                ".js",
                "assets.extractedScripts",
                "JS",
                analysis.InlineScripts
            );

            run.Delete(indexFile);
            run.Report(Finding.Changed("assets.removedIndex", "Deleted Index.cshtml", [new Evidence(indexFile.Path)]));
        });
    }

    private static (string? Org, string? App) AppIdentity(ReadFile<FormsApplicationMetadataDocument>? metadata)
    {
        if (metadata is null)
            return (null, null);

        return new V9ApplicationMetadataParser(metadata.Document).TryParseApplication(out var app, out _)
            ? (app.Id.Org, app.Id.App)
            : (null, null);
    }

    private static V9BrowserAssets ReplacePlaceholders(V9BrowserAssets assets, string? org, string? app)
    {
        if (org is null && app is null)
            return assets;

        return new V9BrowserAssets(
            [
                .. assets.Stylesheets.Select(s =>
                {
                    var url = ReplaceUrl(s.Url, org, app);
                    return url == s.Url ? s : new V9BrowserStylesheet(url, s.Crossorigin, s.Integrity, s.Media);
                }),
            ],
            [
                .. assets.Scripts.Select(s =>
                {
                    var url = ReplaceUrl(s.Url, org, app);
                    return url == s.Url
                        ? s
                        : new V9BrowserScript(url, s.Type, s.Async, s.Defer, s.Nomodule, s.Crossorigin, s.Integrity);
                }),
            ]
        );
    }

    private static string ReplaceUrl(string url, string? org, string? app)
    {
        if (org is not null)
            url = url.Replace("@ViewBag.Org", org, StringComparison.Ordinal);
        if (app is not null)
            url = url.Replace("@ViewBag.App", app, StringComparison.Ordinal);
        return url;
    }

    private static void ExtractInline(
        MigrationRun run,
        RawEdit edit,
        AppPath folder,
        string name,
        string extension,
        string code,
        string language,
        IReadOnlyList<string> blocks
    )
    {
        if (blocks.Count == 0)
            return;

        var existing = run.Open(edit)
            .ToDictionary(file => file.Path.Value, file => file.Bytes, StringComparer.OrdinalIgnoreCase);
        var created = new List<AppPath>(blocks.Count);

        for (var i = 0; i < blocks.Count; i++)
        {
            var stem = blocks.Count == 1 ? name : $"{name}-{i}";
            var bytes = Encoding.UTF8.GetBytes(blocks[i]);
            if (ChooseDestination(folder, stem, extension, bytes, existing) is not { } destination)
                continue;

            run.Create(edit, destination, bytes);
            existing[destination.Value] = bytes;
            created.Add(destination);
        }

        if (created.Count == 0)
            return;

        run.Report(
            Finding.Changed(
                code,
                $"Extracted {created.Count} inline {language} block(s) to /{folder.Value}/",
                [.. created.Select(path => new Evidence(path))]
            )
        );
    }

    private static AppPath? ChooseDestination(
        AppPath folder,
        string stem,
        string extension,
        byte[] bytes,
        Dictionary<string, ReadOnlyMemory<byte>> existing
    )
    {
        var candidate = folder.Combine(stem + extension);
        var suffix = 1;
        while (existing.TryGetValue(candidate.Value, out var current))
        {
            // An interrupted earlier run may already have written this asset before deleting Index.cshtml.
            if (current.Span.SequenceEqual(bytes))
                return null;

            candidate = folder.Combine($"{stem}-{suffix}{extension}");
            suffix++;
        }

        return candidate;
    }

    private static Finding Review(AppPath index, string message, ValueList<Evidence> evidence = default) =>
        Finding.Manual("assets.reviewIndex", message, evidence.Count > 0 ? evidence : [new Evidence(index)]);

    private static string RazorContext(IndexRazorDirective directive)
    {
        var context = directive
            .Context.Replace("\n", " ", StringComparison.Ordinal)
            .Replace("\r", "", StringComparison.Ordinal)
            .Trim();
        var token = directive.IsCodeBlock ? "@{ (code block)" : directive.Token;
        return $"\n- {token} at: {context}";
    }
}
