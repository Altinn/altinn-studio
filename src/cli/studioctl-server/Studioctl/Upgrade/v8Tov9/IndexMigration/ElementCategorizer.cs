using AngleSharp.Dom;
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
                result.UnexpectedElements.Add(new UnexpectedElement(element.TagName, Region(element)));
        }
        return result;
    }

    private static IndexRegion Region(IElement element)
    {
        for (var parent = element.ParentElement; parent is not null; parent = parent.ParentElement)
        {
            if (parent.TagName.Equals("head", StringComparison.OrdinalIgnoreCase))
                return IndexRegion.Head;
            if (parent.TagName.Equals("body", StringComparison.OrdinalIgnoreCase))
                return IndexRegion.Body;
        }
        return IndexRegion.Document;
    }
}
