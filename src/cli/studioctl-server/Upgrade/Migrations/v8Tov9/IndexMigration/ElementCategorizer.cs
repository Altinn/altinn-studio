using AngleSharp.Html.Dom;

namespace Altinn.Studio.Cli.Upgrade.v8Tov9.IndexMigration;

internal static class ElementCategorizer
{
    internal static CategorizationResult Categorize(IHtmlDocument document)
    {
        var result = new CategorizationResult();
        foreach (var element in document.All)
        {
            if (StandardElementMatcher.IsStandardElement(element, out var asset))
                result.FrameworkAssets |= asset;
            else if (!KnownCustomizationMatcher.TryAdd(element, result))
                result.HasUnexpectedElements = true;
        }
        return result;
    }
}
