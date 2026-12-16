using System.Diagnostics.CodeAnalysis;
using Altinn.Studio.Common.Serialization;

namespace Altinn.Studio.Common.Domain.App;

/// <summary>
/// Compares an assets file with the configuration v9 writes.
/// </summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed class V9BrowserAssetsParser
{
    internal const string StylesheetsName = "stylesheets";
    internal const string ScriptsName = "scripts";
    internal const string UrlName = "url";
    internal const string CrossoriginName = "crossorigin";
    internal const string IntegrityName = "integrity";
    internal const string MediaName = "media";
    internal const string TypeName = "type";
    internal const string AsyncName = "async";
    internal const string DeferName = "defer";
    internal const string NomoduleName = "nomodule";
    internal const string ModuleTypeValue = "module";

    private readonly FormsBrowserAssetsDocument _document;

    /// <summary>A parser of the assets in a document.</summary>
    public V9BrowserAssetsParser(FormsBrowserAssetsDocument document)
    {
        SerializationCompat.ThrowIfNull(document, nameof(document));
        _document = document;
    }

    /// <summary>
    /// Whether the document represents the exact same configuration as <paramref name="expected"/>, with exact
    /// property names, no repeated properties, and no unknown properties. Comments, whitespace, key order, and
    /// trailing commas do not matter.
    /// </summary>
    public bool Matches(V9BrowserAssets expected)
    {
        SerializationCompat.ThrowIfNull(expected, nameof(expected));
        using var reader = AppFileJson.CreateReader();
        return reader.TryRead(V9BrowserAssetsWriter.Format(expected), out var root, out _)
            && AppFileJson.SameValue(_document.Root, root);
    }
}

/// <summary>Script <c>type</c> values supported in <c>App/config/assets.json</c> by v9.</summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
enum V9BrowserScriptType
{
    /// <summary>ES module script (<c>type="module"</c>).</summary>
    Module,
}

/// <summary>An external stylesheet declared in <c>App/config/assets.json</c>.</summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed record V9BrowserStylesheet
{
    /// <summary>Creates a stylesheet asset.</summary>
    [SuppressMessage(
        "Design",
        "CA1054:URI-like parameters should not be strings",
        Justification = "Asset URLs in assets.json are written verbatim as strings, including relative paths."
    )]
    public V9BrowserStylesheet(string url, bool crossorigin = false, string? integrity = null, string? media = null)
    {
        SerializationCompat.ThrowIfNull(url, nameof(url));
        Url = url;
        Crossorigin = crossorigin;
        Integrity = integrity;
        Media = media;
    }

    /// <summary>The URL of the stylesheet.</summary>
    [SuppressMessage(
        "Design",
        "CA1056:URI-like properties should not be strings",
        Justification = "Asset URLs in assets.json are written verbatim as strings, including relative paths."
    )]
    public string Url { get; }

    /// <summary>Whether the link carries <c>crossorigin="anonymous"</c>.</summary>
    public bool Crossorigin { get; }

    /// <summary>Subresource Integrity hash, or <c>null</c>.</summary>
    public string? Integrity { get; }

    /// <summary>CSS media query, or <c>null</c>.</summary>
    public string? Media { get; }
}

/// <summary>An external script declared in <c>App/config/assets.json</c>.</summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed record V9BrowserScript
{
    /// <summary>Creates a script asset.</summary>
    [SuppressMessage(
        "Design",
        "CA1054:URI-like parameters should not be strings",
        Justification = "Asset URLs in assets.json are written verbatim as strings, including relative paths."
    )]
    public V9BrowserScript(
        string url,
        V9BrowserScriptType? type = null,
        bool isAsync = false,
        bool defer = false,
        bool nomodule = false,
        bool crossorigin = false,
        string? integrity = null
    )
    {
        SerializationCompat.ThrowIfNull(url, nameof(url));
        Url = url;
        Type = type;
        Async = isAsync;
        Defer = defer;
        Nomodule = nomodule;
        Crossorigin = crossorigin;
        Integrity = integrity;
    }

    /// <summary>The URL of the script.</summary>
    [SuppressMessage(
        "Design",
        "CA1056:URI-like properties should not be strings",
        Justification = "Asset URLs in assets.json are written verbatim as strings, including relative paths."
    )]
    public string Url { get; }

    /// <summary>Script type, or <c>null</c> for a classic script.</summary>
    public V9BrowserScriptType? Type { get; }

    /// <summary>Whether the script carries the <c>async</c> attribute.</summary>
    public bool Async { get; }

    /// <summary>Whether the script carries the <c>defer</c> attribute.</summary>
    public bool Defer { get; }

    /// <summary>Whether the script carries the <c>nomodule</c> attribute.</summary>
    public bool Nomodule { get; }

    /// <summary>Whether the script carries <c>crossorigin="anonymous"</c>.</summary>
    public bool Crossorigin { get; }

    /// <summary>Subresource Integrity hash, or <c>null</c>.</summary>
    public string? Integrity { get; }
}

/// <summary>The external stylesheets and scripts v9 loads from <c>App/config/assets.json</c>.</summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed record V9BrowserAssets
{
    /// <summary>Creates a browser assets configuration.</summary>
    public V9BrowserAssets(ValueList<V9BrowserStylesheet> stylesheets, ValueList<V9BrowserScript> scripts)
    {
        Stylesheets = stylesheets;
        Scripts = scripts;
    }

    /// <summary>External stylesheets in load order.</summary>
    public ValueList<V9BrowserStylesheet> Stylesheets { get; }

    /// <summary>External scripts in load order.</summary>
    public ValueList<V9BrowserScript> Scripts { get; }

    /// <summary>Whether at least one external stylesheet or script is configured.</summary>
    public bool HasContent => Stylesheets.Count > 0 || Scripts.Count > 0;
}
