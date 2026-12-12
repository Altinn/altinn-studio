using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Altinn.Studio.StudioctlServer.Upgrades.Migrations.v8Tov9.IndexMigration;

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
    public BrowserAssetsConfiguration Generate()
    {
        var externalStylesheets = _categorizationResult
            .KnownCustomizations.Where(c =>
                c.CustomizationType == CustomizationType.ExternalStylesheet && c.Asset != null
            )
            .Select(c => c.Asset)
            .OfType<BrowserStylesheet>()
            .Select(ReplaceViewBagPlaceholders)
            .ToList();

        var externalScripts = _categorizationResult
            .KnownCustomizations.Where(c => c.CustomizationType == CustomizationType.ExternalScript && c.Asset != null)
            .Select(c => c.Asset)
            .OfType<BrowserScript>()
            .Select(ReplaceViewBagPlaceholders)
            .ToList();

        return new BrowserAssetsConfiguration { Stylesheets = externalStylesheets, Scripts = externalScripts };
    }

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

        return url;
    }

    public static byte[] Serialize(BrowserAssetsConfiguration config) =>
        JsonSerializer.SerializeToUtf8Bytes(config, _jsonOptions);

    /// <summary>Compare the whole object. Deserializing to the generated type would drop unknown properties.</summary>
    public static bool Matches(byte[] existing, BrowserAssetsConfiguration generated)
    {
        try
        {
            var options = new JsonDocumentOptions
            {
                AllowDuplicateProperties = false,
                AllowTrailingCommas = true,
                CommentHandling = JsonCommentHandling.Skip,
            };
            var document = JsonNode.Parse(Utf8TextFile.Decode(existing).Text, documentOptions: options);
            return JsonNode.DeepEquals(document, JsonSerializer.SerializeToNode(generated, _jsonOptions));
        }
        catch (Exception ex) when (ex is JsonException or DecoderFallbackException)
        {
            return false;
        }
    }
}
