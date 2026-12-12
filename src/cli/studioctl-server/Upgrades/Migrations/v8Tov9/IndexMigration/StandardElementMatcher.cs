using System.Text.RegularExpressions;
using AngleSharp.Dom;

namespace Altinn.Studio.Cli.Upgrade.v8Tov9.IndexMigration;

/// <summary>
/// Matches standard framework elements that are expected in Index.cshtml.
/// Uses strict whitelist matching - only exact known patterns are recognized.
/// </summary>
internal sealed partial class StandardElementMatcher
{
    private readonly StrictScriptAnalyzer _scriptAnalyzer = new();

    /// <summary>
    /// Checks if an element is a standard framework element
    /// </summary>
    /// <param name="element">The element to check</param>
    /// <param name="asset">The frontend file matched, or None for other elements.</param>
    /// <returns>True if this is a standard framework element</returns>
    public bool IsStandardElement(IElement element, out FrameworkAssets asset)
    {
        asset = FrameworkAssets.None;

        var tagName = element.TagName.ToLowerInvariant();

        return tagName switch
        {
            "html" => IsStandardHtmlElement(element),
            "head" or "body" => true,
            "meta" => IsStandardMetaTag(element),
            "title" => !string.IsNullOrWhiteSpace(element.TextContent),
            "link" => IsStandardLinkElement(element, out asset),
            "div" => IsStandardDiv(element),
            "script" => IsStandardScript(element, out asset),
            "style" => IsStandardStyle(element),
            _ => false,
        };
    }

    private static bool IsStandardHtmlElement(IElement element)
    {
        // html element should have lang attribute (typically "no" or "nb" or "en")
        var attrs = GetAttributes(element);

        // Allow: lang only, or lang + class (some templates add class)
        if (attrs.TryGetValue("lang", out var lang) && !string.IsNullOrEmpty(lang))
        {
            // Check for unexpected attributes beyond lang and class
            var allowedAttrs = new HashSet<string> { "lang", "class" };
            return attrs.Keys.All(k => allowedAttrs.Contains(k));
        }

        return false;
    }

    private static bool IsStandardMetaTag(IElement element)
    {
        var attrs = GetAttributes(element);

        // STRICT: charset meta - must be ONLY charset="utf-8"
        if (attrs.TryGetValue("charset", out var charset))
        {
            return attrs.Count == 1 && charset.Equals("utf-8", StringComparison.OrdinalIgnoreCase);
        }

        // STRICT: viewport meta - must have exactly name="viewport" and content with exact value
        if (attrs.TryGetValue("name", out var name) && name.Equals("viewport", StringComparison.OrdinalIgnoreCase))
        {
            if (attrs.Count == 2 && attrs.TryGetValue("content", out var content))
            {
                var normalizedContent = Regex.Replace(content, @"\s+", "");
                return normalizedContent == "width=device-width,initial-scale=1,shrink-to-fit=no";
            }
            return false;
        }

        // STRICT: X-UA-Compatible meta - must have exactly http-equiv and content
        if (
            attrs.TryGetValue("http-equiv", out var httpEquiv)
            && httpEquiv.Equals("X-UA-Compatible", StringComparison.OrdinalIgnoreCase)
        )
        {
            return attrs.Count == 2
                && attrs.TryGetValue("content", out var content)
                && content.Equals("IE=edge", StringComparison.OrdinalIgnoreCase);
        }

        return false;
    }

    private static bool IsStandardLinkElement(IElement element, out FrameworkAssets asset)
    {
        asset = FrameworkAssets.None;
        var attrs = GetAttributes(element);

        var rel = attrs.GetValueOrDefault("rel");
        var href = attrs.GetValueOrDefault("href");

        if (string.IsNullOrWhiteSpace(href))
        {
            return false;
        }

        // STRICT: Favicon link - rel="icon" and href contains "favicon"
        if (rel?.Equals("icon", StringComparison.OrdinalIgnoreCase) == true)
        {
            return href.Contains("favicon", StringComparison.OrdinalIgnoreCase);
        }

        // STRICT: Framework CSS - must match altinncdn.no/.../altinn-app-frontend.css pattern
        if (rel?.Equals("stylesheet", StringComparison.OrdinalIgnoreCase) == true)
        {
            if (FrameworkCssPattern().IsMatch(href))
            {
                asset = FrameworkAssets.HostedStylesheet;
                return true;
            }

            // Localhost framework CSS - used during local development, should not be migrated
            if (LocalhostFrameworkCssPattern().IsMatch(href))
            {
                asset = FrameworkAssets.LocalStylesheet;
                return true;
            }

            // The generated HTML manages Altinn DIN and the Fortawesome toolkit is deprecated.
            return AltinnDinFontCssPattern().IsMatch(href) || FortawesomeToolkitCssPattern().IsMatch(href);
        }

        return false;
    }

    private bool IsStandardScript(IElement element, out FrameworkAssets asset)
    {
        asset = FrameworkAssets.None;

        var src = element.GetAttribute("src");

        if (!string.IsNullOrWhiteSpace(src))
        {
            if (FrameworkJsPattern().IsMatch(src))
            {
                asset = FrameworkAssets.HostedScript;
                return true;
            }

            // Localhost framework JS - used during local development, should not be migrated
            if (LocalhostFrameworkJsPattern().IsMatch(src))
            {
                asset = FrameworkAssets.LocalScript;
                return true;
            }

            return false;
        }

        var content = element.TextContent?.Trim();
        if (string.IsNullOrWhiteSpace(content))
        {
            return false;
        }

        return _scriptAnalyzer.Analyze(content).IsStandard;
    }

    private static bool IsStandardStyle(IElement element)
    {
        var content = element.TextContent?.Trim();
        if (string.IsNullOrWhiteSpace(content))
        {
            return false;
        }

        // STRICT: Only exact match for html, body { height: 100%; }
        return IsExactHeightStyle(content);
    }

    private static bool IsExactHeightStyle(string content)
    {
        // Normalize: remove all whitespace, lowercase
        var normalized = Regex.Replace(content, @"\s+", "").ToLowerInvariant();

        // Accept only these exact normalized forms
        var exactPatterns = new[]
        {
            "html,body{height:100%;}",
            "html,body{height:100%}",
            "body,html{height:100%;}",
            "body,html{height:100%}",
        };

        return exactPatterns.Contains(normalized);
    }

    private static bool IsStandardDiv(IElement element)
    {
        var id = element.GetAttribute("id");
        var className = element.GetAttribute("class") ?? string.Empty;
        var normalizedClass = NormalizeClassName(className);

        // STRICT: Root div - id="root" with specific allowed class combinations
        if (id?.Equals("root", StringComparison.OrdinalIgnoreCase) == true)
        {
            var allowedClasses = new[]
            {
                "", // no class
                "d-flex flex-column media-body", // old template pattern
            };

            return allowedClasses.Contains(normalizedClass);
        }

        // STRICT: Wrapper div - exact class combination, direct child of body
        if (string.IsNullOrEmpty(id) && normalizedClass == "d-flex flex-column media-body")
        {
            var parent = element.ParentElement;
            return parent?.TagName.Equals("body", StringComparison.OrdinalIgnoreCase) == true;
        }

        // STRICT: Plain wrapper div containing root (no id, no class)
        if (string.IsNullOrEmpty(id) && string.IsNullOrEmpty(className))
        {
            return element.QuerySelector("#root") != null;
        }

        return false;
    }

    private static string NormalizeClassName(string className)
    {
        if (string.IsNullOrWhiteSpace(className))
            return "";

        var classes = className
            .Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Select(c => c.Trim().ToLowerInvariant())
            .OrderBy(c => c)
            .ToArray();

        return string.Join(" ", classes);
    }

    private static Dictionary<string, string> GetAttributes(IElement element)
    {
        return element.Attributes.ToDictionary(a => a.Name.ToLowerInvariant(), a => a.Value);
    }

    /// <summary>
    /// Matches: https://altinncdn.no/toolkits/altinn-app-frontend/{version}/altinn-app-frontend.js
    /// Version can be: 4, 4.23.5, 4.23.1-pr.xxx, [[frontendVersion]], etc.
    /// </summary>
    [GeneratedRegex(
        @"^https://altinncdn\.no/toolkits/altinn-app-frontend/[^/]+/altinn-app-frontend\.js$",
        RegexOptions.IgnoreCase
    )]
    private static partial Regex FrameworkJsPattern();

    /// <summary>
    /// Matches: https://altinncdn.no/toolkits/altinn-app-frontend/{version}/altinn-app-frontend.css
    /// </summary>
    [GeneratedRegex(
        @"^https://altinncdn\.no/toolkits/altinn-app-frontend/[^/]+/altinn-app-frontend\.css$",
        RegexOptions.IgnoreCase
    )]
    private static partial Regex FrameworkCssPattern();

    /// <summary>
    /// Matches: https://altinncdn.no/fonts/altinn-din/altinn-din.css
    /// This font is managed by the generated HTML and should not be migrated to assets.json.
    /// </summary>
    [GeneratedRegex(@"^https://altinncdn\.no/fonts/altinn-din/altinn-din\.css$", RegexOptions.IgnoreCase)]
    private static partial Regex AltinnDinFontCssPattern();

    /// <summary>
    /// Matches: https://altinncdn.no/toolkits/fortawesome/...
    /// These deprecated Fortawesome toolkit fonts should not be migrated to assets.json.
    /// </summary>
    [GeneratedRegex(@"^https://altinncdn\.no/toolkits/fortawesome/", RegexOptions.IgnoreCase)]
    private static partial Regex FortawesomeToolkitCssPattern();

    /// <summary>
    /// Matches localhost URLs loading altinn-app-frontend.js (any port).
    /// These are used during local development and should not be migrated.
    /// </summary>
    [GeneratedRegex(@"^https?://localhost(:\d+)?/altinn-app-frontend\.js$", RegexOptions.IgnoreCase)]
    private static partial Regex LocalhostFrameworkJsPattern();

    /// <summary>
    /// Matches localhost URLs loading altinn-app-frontend.css (any port).
    /// These are used during local development and should not be migrated.
    /// </summary>
    [GeneratedRegex(@"^https?://localhost(:\d+)?/altinn-app-frontend\.css$", RegexOptions.IgnoreCase)]
    private static partial Regex LocalhostFrameworkCssPattern();
}
