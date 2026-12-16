using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using Altinn.Studio.Common.Serialization;

namespace Altinn.Studio.Common.Domain.App;

/// <summary>
/// Parses the external stylesheets and scripts in a <see cref="FormsBrowserAssetsDocument"/> as a v9 app reads them,
/// and checks whether the document already states the exact same configuration without extra or repeated properties.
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

    /// <summary>Parses the stylesheets and scripts as a v9 app reads them, or says what is wrong and where.</summary>
    public bool TryParse(
        [NotNullWhen(true)] out V9BrowserAssets? value,
        [NotNullWhen(false)] out AppFileProblem? problem
    )
    {
        value = null;
        if (
            !TryParseStylesheets(out ValueList<V9BrowserStylesheet> stylesheets, out problem)
            || !TryParseScripts(out ValueList<V9BrowserScript> scripts, out problem)
        )
        {
            return false;
        }

        value = new V9BrowserAssets(stylesheets, scripts);
        return true;
    }

    /// <summary>
    /// Whether the document represents the exact same configuration as <paramref name="expected"/>, with exact
    /// property names, no repeated properties, and no unknown properties. Comments, whitespace, key order, and
    /// trailing commas do not matter.
    /// </summary>
    public bool Matches(V9BrowserAssets expected)
    {
        SerializationCompat.ThrowIfNull(expected, nameof(expected));
        NanoJsonValue root = _document.Root;
        if (root.Type != NanoJsonType.Object)
        {
            return false;
        }

        bool sawStylesheets = false;
        bool sawScripts = false;
        NanoJsonValue stylesheetsNode = default;
        NanoJsonValue scriptsNode = default;
        foreach (NanoJsonProperty property in root.EnumerateObject())
        {
            if (property.IsPropertyName(StylesheetsName.AsSpan()))
            {
                if (sawStylesheets)
                {
                    return false;
                }

                sawStylesheets = true;
                stylesheetsNode = property.Value;
            }
            else if (property.IsPropertyName(ScriptsName.AsSpan()))
            {
                if (sawScripts)
                {
                    return false;
                }

                sawScripts = true;
                scriptsNode = property.Value;
            }
            else
            {
                return false;
            }
        }

        if (!sawStylesheets || !sawScripts)
        {
            return false;
        }

        return MatchesStylesheets(stylesheetsNode, expected.Stylesheets)
            && MatchesScripts(scriptsNode, expected.Scripts);
    }

    private bool TryParseStylesheets(
        out ValueList<V9BrowserStylesheet> stylesheets,
        [NotNullWhen(false)] out AppFileProblem? problem
    )
    {
        stylesheets = [];
        problem = null;
        int count = AppFileJson.Find(_document.Root, StylesheetsName, out NanoJsonProperty list, exactCase: false);
        if (count > 1)
        {
            problem = new AppFileProblem(
                AppFileProblemKind.Repeated,
                "/" + StylesheetsName,
                _document.Range(list.Value)
            );
            return false;
        }

        if (count == 0 || list.Value.Type == NanoJsonType.Null)
        {
            return true;
        }

        if (list.Value.Type != NanoJsonType.Array)
        {
            problem = new AppFileProblem(
                AppFileProblemKind.WrongType,
                "/" + StylesheetsName,
                _document.Range(list.Value)
            );
            return false;
        }

        var items = new List<V9BrowserStylesheet>(list.Value.Count);
        int index = 0;
        foreach (NanoJsonValue item in list.Value.EnumerateArray())
        {
            string prefix = $"/{StylesheetsName}/{index}";
            if (item.Type != NanoJsonType.Object)
            {
                problem = new AppFileProblem(AppFileProblemKind.WrongType, prefix, _document.Range(item));
                return false;
            }

            if (
                !TryReadRequiredString(item, prefix, UrlName, out string? url, out problem)
                || !TryReadBool(item, prefix, CrossoriginName, out bool crossorigin, out problem)
                || !TryReadOptionalString(item, prefix, IntegrityName, out string? integrity, out problem)
                || !TryReadOptionalString(item, prefix, MediaName, out string? media, out problem)
            )
            {
                return false;
            }

            items.Add(new V9BrowserStylesheet(url, crossorigin, integrity, media));
            index++;
        }

        stylesheets = [.. items];
        return true;
    }

    private bool TryParseScripts(
        out ValueList<V9BrowserScript> scripts,
        [NotNullWhen(false)] out AppFileProblem? problem
    )
    {
        scripts = [];
        problem = null;
        int count = AppFileJson.Find(_document.Root, ScriptsName, out NanoJsonProperty list, exactCase: false);
        if (count > 1)
        {
            problem = new AppFileProblem(AppFileProblemKind.Repeated, "/" + ScriptsName, _document.Range(list.Value));
            return false;
        }

        if (count == 0 || list.Value.Type == NanoJsonType.Null)
        {
            return true;
        }

        if (list.Value.Type != NanoJsonType.Array)
        {
            problem = new AppFileProblem(AppFileProblemKind.WrongType, "/" + ScriptsName, _document.Range(list.Value));
            return false;
        }

        var items = new List<V9BrowserScript>(list.Value.Count);
        int index = 0;
        foreach (NanoJsonValue item in list.Value.EnumerateArray())
        {
            string prefix = $"/{ScriptsName}/{index}";
            if (item.Type != NanoJsonType.Object)
            {
                problem = new AppFileProblem(AppFileProblemKind.WrongType, prefix, _document.Range(item));
                return false;
            }

            if (
                !TryReadRequiredString(item, prefix, UrlName, out string? url, out problem)
                || !TryReadScriptType(item, prefix, out V9BrowserScriptType? scriptType, out problem)
                || !TryReadBool(item, prefix, AsyncName, out bool isAsync, out problem)
                || !TryReadBool(item, prefix, DeferName, out bool defer, out problem)
                || !TryReadBool(item, prefix, NomoduleName, out bool nomodule, out problem)
                || !TryReadBool(item, prefix, CrossoriginName, out bool crossorigin, out problem)
                || !TryReadOptionalString(item, prefix, IntegrityName, out string? integrity, out problem)
            )
            {
                return false;
            }

            items.Add(new V9BrowserScript(url, scriptType, isAsync, defer, nomodule, crossorigin, integrity));
            index++;
        }

        scripts = [.. items];
        return true;
    }

    private bool TryReadRequiredString(
        NanoJsonValue obj,
        string prefix,
        string name,
        [NotNullWhen(true)] out string? value,
        [NotNullWhen(false)] out AppFileProblem? problem
    )
    {
        if (
            !AppFileJson.TryReadString(
                obj,
                name,
                out value,
                out AppFileProblemKind wrong,
                out NanoJsonValue at,
                exactCase: false
            )
        )
        {
            problem = new AppFileProblem(wrong, prefix + "/" + name, _document.Range(at));
            return false;
        }

        if (value is null)
        {
            problem = new AppFileProblem(AppFileProblemKind.Missing, prefix + "/" + name, _document.Range(obj));
            return false;
        }

        problem = null;
        return true;
    }

    private bool TryReadOptionalString(
        NanoJsonValue obj,
        string prefix,
        string name,
        out string? value,
        [NotNullWhen(false)] out AppFileProblem? problem
    )
    {
        if (
            !AppFileJson.TryReadString(
                obj,
                name,
                out value,
                out AppFileProblemKind wrong,
                out NanoJsonValue at,
                exactCase: false
            )
        )
        {
            problem = new AppFileProblem(wrong, prefix + "/" + name, _document.Range(at));
            return false;
        }

        problem = null;
        return true;
    }

    private bool TryReadBool(
        NanoJsonValue obj,
        string prefix,
        string name,
        out bool value,
        [NotNullWhen(false)] out AppFileProblem? problem
    )
    {
        value = false;
        problem = null;
        int count = AppFileJson.Find(obj, name, out NanoJsonProperty property, exactCase: false);
        if (count == 0)
        {
            return true;
        }

        if (count > 1)
        {
            problem = new AppFileProblem(
                AppFileProblemKind.Repeated,
                prefix + "/" + name,
                _document.Range(property.Value)
            );
            return false;
        }

        if (property.Value.TryGetBool(out value))
        {
            return true;
        }

        problem = new AppFileProblem(
            AppFileProblemKind.WrongType,
            prefix + "/" + name,
            _document.Range(property.Value)
        );
        return false;
    }

    private bool TryReadScriptType(
        NanoJsonValue obj,
        string prefix,
        out V9BrowserScriptType? value,
        [NotNullWhen(false)] out AppFileProblem? problem
    )
    {
        value = null;
        if (
            !AppFileJson.TryReadString(
                obj,
                TypeName,
                out string? text,
                out AppFileProblemKind wrong,
                out NanoJsonValue at,
                exactCase: false
            )
        )
        {
            problem = new AppFileProblem(wrong, prefix + "/" + TypeName, _document.Range(at));
            return false;
        }

        if (text is null)
        {
            problem = null;
            return true;
        }

        if (string.Equals(text, ModuleTypeValue, StringComparison.OrdinalIgnoreCase))
        {
            value = V9BrowserScriptType.Module;
            problem = null;
            return true;
        }

        problem = new AppFileProblem(AppFileProblemKind.WrongType, prefix + "/" + TypeName, _document.Range(at));
        return false;
    }

    private static bool MatchesStylesheets(NanoJsonValue node, ValueList<V9BrowserStylesheet> expected)
    {
        if (node.Type != NanoJsonType.Array || node.Count != expected.Count)
        {
            return false;
        }

        int index = 0;
        foreach (NanoJsonValue item in node.EnumerateArray())
        {
            if (!MatchesStylesheet(item, expected[index]))
            {
                return false;
            }

            index++;
        }

        return true;
    }

    private static bool MatchesStylesheet(NanoJsonValue item, V9BrowserStylesheet expected)
    {
        if (item.Type != NanoJsonType.Object)
        {
            return false;
        }

        bool sawUrl = false;
        bool sawCrossorigin = false;
        bool sawIntegrity = false;
        bool sawMedia = false;
        foreach (NanoJsonProperty property in item.EnumerateObject())
        {
            if (property.IsPropertyName(UrlName.AsSpan()))
            {
                if (
                    sawUrl
                    || !property.Value.TryGetString(out string url)
                    || !string.Equals(url, expected.Url, StringComparison.Ordinal)
                )
                {
                    return false;
                }

                sawUrl = true;
            }
            else if (property.IsPropertyName(CrossoriginName.AsSpan()))
            {
                if (sawCrossorigin || !expected.Crossorigin || !property.Value.TryGetBool(out bool value) || !value)
                {
                    return false;
                }

                sawCrossorigin = true;
            }
            else if (property.IsPropertyName(IntegrityName.AsSpan()))
            {
                if (
                    sawIntegrity
                    || expected.Integrity is null
                    || !property.Value.TryGetString(out string value)
                    || !string.Equals(value, expected.Integrity, StringComparison.Ordinal)
                )
                {
                    return false;
                }

                sawIntegrity = true;
            }
            else if (property.IsPropertyName(MediaName.AsSpan()))
            {
                if (
                    sawMedia
                    || expected.Media is null
                    || !property.Value.TryGetString(out string value)
                    || !string.Equals(value, expected.Media, StringComparison.Ordinal)
                )
                {
                    return false;
                }

                sawMedia = true;
            }
            else
            {
                return false;
            }
        }

        return sawUrl
            && sawCrossorigin == expected.Crossorigin
            && sawIntegrity == (expected.Integrity is not null)
            && sawMedia == (expected.Media is not null);
    }

    private static bool MatchesScripts(NanoJsonValue node, ValueList<V9BrowserScript> expected)
    {
        if (node.Type != NanoJsonType.Array || node.Count != expected.Count)
        {
            return false;
        }

        int index = 0;
        foreach (NanoJsonValue item in node.EnumerateArray())
        {
            if (!MatchesScript(item, expected[index]))
            {
                return false;
            }

            index++;
        }

        return true;
    }

    private static bool MatchesScript(NanoJsonValue item, V9BrowserScript expected)
    {
        if (item.Type != NanoJsonType.Object)
        {
            return false;
        }

        bool sawUrl = false;
        bool sawType = false;
        bool sawAsync = false;
        bool sawDefer = false;
        bool sawNomodule = false;
        bool sawCrossorigin = false;
        bool sawIntegrity = false;
        foreach (NanoJsonProperty property in item.EnumerateObject())
        {
            if (property.IsPropertyName(UrlName.AsSpan()))
            {
                if (
                    sawUrl
                    || !property.Value.TryGetString(out string url)
                    || !string.Equals(url, expected.Url, StringComparison.Ordinal)
                )
                {
                    return false;
                }

                sawUrl = true;
            }
            else if (property.IsPropertyName(TypeName.AsSpan()))
            {
                if (
                    sawType
                    || expected.Type != V9BrowserScriptType.Module
                    || !property.Value.TryGetString(out string value)
                    || !string.Equals(value, ModuleTypeValue, StringComparison.Ordinal)
                )
                {
                    return false;
                }

                sawType = true;
            }
            else if (property.IsPropertyName(AsyncName.AsSpan()))
            {
                if (sawAsync || !expected.Async || !property.Value.TryGetBool(out bool value) || !value)
                {
                    return false;
                }

                sawAsync = true;
            }
            else if (property.IsPropertyName(DeferName.AsSpan()))
            {
                if (sawDefer || !expected.Defer || !property.Value.TryGetBool(out bool value) || !value)
                {
                    return false;
                }

                sawDefer = true;
            }
            else if (property.IsPropertyName(NomoduleName.AsSpan()))
            {
                if (sawNomodule || !expected.Nomodule || !property.Value.TryGetBool(out bool value) || !value)
                {
                    return false;
                }

                sawNomodule = true;
            }
            else if (property.IsPropertyName(CrossoriginName.AsSpan()))
            {
                if (sawCrossorigin || !expected.Crossorigin || !property.Value.TryGetBool(out bool value) || !value)
                {
                    return false;
                }

                sawCrossorigin = true;
            }
            else if (property.IsPropertyName(IntegrityName.AsSpan()))
            {
                if (
                    sawIntegrity
                    || expected.Integrity is null
                    || !property.Value.TryGetString(out string value)
                    || !string.Equals(value, expected.Integrity, StringComparison.Ordinal)
                )
                {
                    return false;
                }

                sawIntegrity = true;
            }
            else
            {
                return false;
            }
        }

        return sawUrl
            && sawType == (expected.Type is not null)
            && sawAsync == expected.Async
            && sawDefer == expected.Defer
            && sawNomodule == expected.Nomodule
            && sawCrossorigin == expected.Crossorigin
            && sawIntegrity == (expected.Integrity is not null);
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
