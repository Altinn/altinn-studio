using AngleSharp.Dom;

namespace Altinn.Studio.Cli.Upgrade.v8Tov9.IndexMigration;

/// <summary>Classifies content left after template elements and framework URLs have been matched.</summary>
internal static class KnownCustomizationMatcher
{
    internal static bool TryAdd(IElement element, CategorizationResult result)
    {
        switch (element.TagName.ToLowerInvariant())
        {
            case "link":
                var href = element.GetAttribute("href");
                if (
                    element.GetAttribute("rel")?.Equals("stylesheet", StringComparison.OrdinalIgnoreCase) != true
                    || string.IsNullOrWhiteSpace(href)
                )
                    return false;
                result.Stylesheets.Add(ExtractStylesheetAsset(element, href));
                return true;

            case "script":
                var src = element.GetAttribute("src");
                if (!string.IsNullOrWhiteSpace(src))
                {
                    result.Scripts.Add(ExtractScriptAsset(element, src));
                    return true;
                }

                var script = element.TextContent.Trim();
                if (script.Length == 0)
                    return false;
                var analysis = StrictScriptAnalyzer.Analyze(script);
                if (!analysis.IsStandard)
                    result.InlineScripts.Add(
                        new InlineBlock(analysis.Classification, analysis.CleanedContent ?? script)
                    );
                return true;

            case "style":
                var css = element.TextContent.Trim();
                if (css.Length == 0)
                    return false;
                var style = StrictStyleAnalyzer.Analyze(css);
                // The exact template was already recognized. If no custom rule is left in a
                // different style block we cannot show that deleting it is safe.
                if (style.IsStandard)
                    return false;
                result.InlineStyles.Add(new InlineBlock(style.Classification, style.CleanedContent ?? css));
                return true;

            default:
                return false;
        }
    }

    /// <summary>
    /// Extracts script attributes into a BrowserScript
    /// </summary>
    private static BrowserScript ExtractScriptAsset(IElement element, string src)
    {
        var type = element.GetAttribute("type");
        var scriptType =
            type?.Equals("module", StringComparison.OrdinalIgnoreCase) == true
                ? BrowserScriptType.Module
                : (BrowserScriptType?)null;

        return new BrowserScript
        {
            Url = src,
            Type = scriptType,
            Async = element.HasAttribute("async"),
            Defer = element.HasAttribute("defer"),
            Nomodule = element.HasAttribute("nomodule"),
            Crossorigin = element.HasAttribute("crossorigin"),
            Integrity = element.GetAttribute("integrity"),
        };
    }

    /// <summary>
    /// Extracts stylesheet attributes into a BrowserStylesheet
    /// </summary>
    private static BrowserStylesheet ExtractStylesheetAsset(IElement element, string href)
    {
        return new BrowserStylesheet
        {
            Url = href,
            Crossorigin = element.HasAttribute("crossorigin"),
            Integrity = element.GetAttribute("integrity"),
            Media = element.GetAttribute("media"),
        };
    }
}
