using System.Text.Json;
using System.Text.Json.Nodes;

namespace Altinn.Studio.Cli.Upgrade.v8Tov9.IndexMigration;

/// <summary>
/// Generates assets.json configuration from categorization results
/// </summary>
internal sealed class AssetsConfigGenerator
{
    private static readonly JsonSerializerOptions _jsonOptions = new()
    {
        WriteIndented = true,
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull,
    };

    private readonly CategorizationResult _categorizationResult;
    private readonly string? _org;
    private readonly string? _app;

    public AssetsConfigGenerator(CategorizationResult categorizationResult, string? org = null, string? app = null)
    {
        _categorizationResult = categorizationResult;
        _org = org;
        _app = app;
    }

    /// <summary>
    /// Generates FrontendConfiguration containing external assets with their attributes
    /// </summary>
    /// <returns>Frontend configuration object</returns>
    public BrowserAssetsConfiguration Generate() =>
        new()
        {
            Stylesheets = [.. _categorizationResult.Stylesheets.Select(ReplaceViewBagPlaceholders)],
            Scripts = [.. _categorizationResult.Scripts.Select(ReplaceViewBagPlaceholders)],
        };

    /// <summary>
    /// Replaces @ViewBag.Org and @ViewBag.App placeholders in stylesheet URLs with actual values
    /// </summary>
    private BrowserStylesheet ReplaceViewBagPlaceholders(BrowserStylesheet asset)
    {
        var url = ReplaceUrlPlaceholders(asset.Url);
        if (url == asset.Url)
        {
            return asset;
        }

        return new BrowserStylesheet
        {
            Url = url,
            Crossorigin = asset.Crossorigin,
            Integrity = asset.Integrity,
            Media = asset.Media,
        };
    }

    /// <summary>
    /// Replaces @ViewBag.Org and @ViewBag.App placeholders in script URLs with actual values
    /// </summary>
    private BrowserScript ReplaceViewBagPlaceholders(BrowserScript asset)
    {
        var url = ReplaceUrlPlaceholders(asset.Url);
        if (url == asset.Url)
        {
            return asset;
        }

        return new BrowserScript
        {
            Url = url,
            Type = asset.Type,
            Async = asset.Async,
            Defer = asset.Defer,
            Nomodule = asset.Nomodule,
            Crossorigin = asset.Crossorigin,
            Integrity = asset.Integrity,
        };
    }

    private string ReplaceUrlPlaceholders(string url)
    {
        if (_org != null)
        {
            url = url.Replace("@ViewBag.Org", _org, StringComparison.Ordinal);
        }

        if (_app != null)
        {
            url = url.Replace("@ViewBag.App", _app, StringComparison.Ordinal);
        }

        return ResolveAgainstAppRoot(url);
    }

    /// <summary>
    /// Makes a relative URL, such as <c>custom.css</c>, absolute from the app's root. In v8 every page was the app's
    /// root, so the browser resolved it to the app's own file. In v9 pages have paths of their own, such as
    /// <c>/org/app/instance/1/guid/Task_1/page</c>, and the same URL would point inside them. A URL with Razor left in
    /// it, or one starting with <c>~</c>, is kept as it is, because only Razor knew what it resolved to.
    /// </summary>
    private string ResolveAgainstAppRoot(string url)
    {
        if (
            _org is null
            || _app is null
            || url.Length == 0
            || url.StartsWith('/')
            || url.StartsWith('#')
            || url.StartsWith('~')
            || url.Contains('@', StringComparison.Ordinal)
            || Uri.TryCreate(url, UriKind.Absolute, out _)
        )
        {
            return url;
        }

        var root = new Uri($"http://app/{_org}/{_app}/");
        var resolved = new Uri(root, url);
        return resolved.PathAndQuery + resolved.Fragment;
    }

    public static byte[] Serialize(BrowserAssetsConfiguration config) =>
        JsonSerializer.SerializeToUtf8Bytes(config, _jsonOptions);

    /// <summary>Compare the whole object. Deserializing to the generated type would drop unknown properties.</summary>
    public static AssetsConflict? CheckExisting(byte[] existing, BrowserAssetsConfiguration generated)
    {
        if (!AppFile.TryDecodeUtf8(existing, out var decoded))
        {
            return new AssetsConflict(AssetsConflictKind.InvalidEncoding);
        }

        try
        {
            var options = new JsonDocumentOptions
            {
                AllowDuplicateProperties = false,
                AllowTrailingCommas = true,
                CommentHandling = JsonCommentHandling.Skip,
            };
            var document = JsonNode.Parse(decoded.Text, documentOptions: options);
            return JsonNode.DeepEquals(document, JsonSerializer.SerializeToNode(generated, _jsonOptions))
                ? null
                : new AssetsConflict(AssetsConflictKind.DifferentContent);
        }
        catch (JsonException)
        {
            return new AssetsConflict(AssetsConflictKind.InvalidJson);
        }
    }
}
