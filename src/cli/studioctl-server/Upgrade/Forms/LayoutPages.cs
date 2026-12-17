using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.Upgrade.Forms;

internal static class LayoutPages
{
    public const int LongWait = 4000;

    public static IEnumerable<(
        T Component,
        Evidence Evidence,
        Frontend3LayoutParser Parser,
        Frontend3LayoutWriter V3,
        V8LayoutWriter V4
    )> Frontend3<T>(IEnumerable<OpenFile<FormsLayoutDocument>> pages)
        where T : Frontend3LayoutComponent
    {
        foreach (var page in pages)
        {
            var parser = new Frontend3LayoutParser(page.Document);
            var v3 = new Frontend3LayoutWriter(page.Edit);
            var v4 = new V8LayoutWriter(page.Edit);
            foreach (var component in parser.Components.OfType<T>())
                yield return (
                    component,
                    new Evidence(page.Path, component.Entry.Range.Start.Line, component.Id),
                    parser,
                    v3,
                    v4
                );
        }
    }

    public static IEnumerable<(LayoutComponentEntry Entry, V8LayoutComponent Component)> Parsed(
        FormsLayoutDocument document
    )
    {
        var parser = new V8LayoutParser(document);
        foreach (var entry in document.Components)
            if (parser.TryParse(entry, out var component, out _))
                yield return (entry, component);
    }

    public static IEnumerable<(
        OpenFile<FormsLayoutDocument> Page,
        LayoutComponentEntry Entry,
        V8LayoutComponent Component,
        V8LayoutWriter V8,
        V9LayoutWriter V9
    )> V8(IEnumerable<OpenFile<FormsLayoutDocument>> pages)
    {
        foreach (var page in pages)
        {
            var v8 = new V8LayoutWriter(page.Edit);
            var v9 = new V9LayoutWriter(page.Edit);
            foreach (var (entry, component) in Parsed(page.Document))
                yield return (page, entry, component, v8, v9);
        }
    }
}
