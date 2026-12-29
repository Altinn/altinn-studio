using System.Collections.Immutable;
using System.Text;
using Altinn.App.Core.Internal.App;

namespace Altinn.App.Core.Tests.Internal.App;

public class LayoutParserTests
{
    private static readonly byte[] _applicationMetadata = Encoding.UTF8.GetBytes(
        """{ "id": "ttd/app", "dataTypes": [{ "id": "model", "appLogic": { "classRef": "Model" } }] }"""
    );

    private static UiFolderFiles Folder(string settings, params (string Page, string Layout)[] pages) =>
        new(
            Encoding.UTF8.GetBytes(settings),
            pages.ToImmutableSortedDictionary(
                p => p.Page,
                p => (ReadOnlyMemory<byte>)Encoding.UTF8.GetBytes(p.Layout),
                StringComparer.Ordinal
            )
        );

    private static string Layout(string component) => $$"""{ "data": { "layout": [{{component}}] } }""";

    [Fact]
    public void One_load_reports_every_broken_layout_with_its_file()
    {
        var folders = new Dictionary<string, UiFolderFiles>
        {
            // A setting the options parser doesn't expect the type of
            ["Task_1"] = Folder(
                """{ "pages": { "order": ["page1"] } }""",
                ("page1", Layout("""{ "id": "a", "type": "Dropdown", "optionsId": "x", "secure": "true" }"""))
            ),
            // A tab that is null
            ["Task_2"] = Folder(
                """{ "pages": { "order": ["page1"] } }""",
                ("page1", Layout("""{ "id": "t", "type": "Tabs", "tabs": [null] }"""))
            ),
            // The same page twice
            ["Task_3"] = Folder(
                """{ "pages": { "order": ["page1", "page1"] } }""",
                ("page1", Layout("""{ "id": "b", "type": "Input" }"""))
            ),
        }.ToImmutableSortedDictionary(StringComparer.Ordinal);
        var files = new AppFiles(_applicationMetadata, ui: new UiFiles(folders: folders));

        var exception = Assert.Throws<ApplicationConfigException>(() => ParsedAppFiles.Parse(files));

        Assert.Contains("ui/Task_1/layouts/page1.json: ", exception.Message);
        Assert.Contains("ui/Task_2/layouts/page1.json: ", exception.Message);
        Assert.Contains("ui/Task_3/Settings.json: The page 'page1' is listed more than once.", exception.Message);
    }

    [Fact]
    public void Layouts_that_can_be_read_are_parsed()
    {
        var folders = new Dictionary<string, UiFolderFiles>
        {
            ["Task_1"] = Folder(
                """{ "pages": { "order": ["page1"] } }""",
                ("page1", Layout("""{ "id": "a", "type": "Input" }"""))
            ),
        }.ToImmutableSortedDictionary(StringComparer.Ordinal);
        var files = new AppFiles(_applicationMetadata, ui: new UiFiles(folders: folders));

        var parsed = ParsedAppFiles.Parse(files);

        var folder = Assert.Single(parsed.UiFolders);
        Assert.Equal("model", folder.DefaultDataTypeId);
        Assert.Equal(["page1"], folder.Pages.Select(p => p.PageId));
    }
}
