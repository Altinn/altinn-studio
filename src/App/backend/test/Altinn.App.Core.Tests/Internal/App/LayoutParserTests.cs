using Altinn.App.Core.Internal.App;
using Microsoft.Extensions.Logging;

namespace Altinn.App.Core.Tests.Internal.App;

public class LayoutParserTests
{
    private const string ApplicationMetadata =
        """{ "id": "ttd/app", "org": "ttd", "dataTypes": [{ "id": "model", "appLogic": { "classRef": "Model" } }] }""";

    private const string Settings = """{ "defaultDataType": "model", "pages": { "order": ["page1"] } }""";

    /// <summary>
    /// An app with a data type with app logic and the given files.
    /// </summary>
    private static TestApp App(params (string Path, string Contents)[] files) =>
        TestApp.Files([(AppFilesLoader.ApplicationMetadataPath, ApplicationMetadata), .. files]);

    private static string Layout(string component) => $$"""{ "data": { "layout": [{{component}}] } }""";

    private static ApplicationConfigException ParseError(TestApp app) =>
        Assert.Throws<ApplicationConfigException>(() => app.Parse());

    [Fact]
    public void One_load_reports_every_broken_layout_with_its_file()
    {
        var app = App(
            // A setting the options parser doesn't expect the type of
            ("ui/Task_1/Settings.json", Settings),
            (
                "ui/Task_1/layouts/page1.json",
                Layout("""{ "id": "a", "type": "Dropdown", "optionsId": "x", "secure": "true" }""")
            ),
            // A tab that is null
            ("ui/Task_2/Settings.json", Settings),
            ("ui/Task_2/layouts/page1.json", Layout("""{ "id": "t", "type": "Tabs", "tabs": [null] }""")),
            // The same page twice
            (
                "ui/Task_3/Settings.json",
                """{ "defaultDataType": "model", "pages": { "order": ["page1", "page1"] } }"""
            ),
            ("ui/Task_3/layouts/page1.json", Layout("""{ "id": "b", "type": "Input" }"""))
        );

        var exception = ParseError(app);

        Assert.Equal(
            ["ui/Task_1/layouts/page1.json", "ui/Task_2/layouts/page1.json", "ui/Task_3/Settings.json"],
            exception.Problems.Select(p => p.Path)
        );
        Assert.Contains("ui/Task_3/Settings.json: The page 'page1' is listed more than once.", exception.Message);
    }

    [Fact]
    public void Layouts_that_can_be_read_are_parsed()
    {
        var app = App(
            ("ui/Task_1/Settings.json", Settings),
            ("ui/Task_1/layouts/page1.json", Layout("""{ "id": "a", "type": "Input" }"""))
        );

        var parsed = app.Parse();

        var folder = Assert.Single(parsed.UiFolders);
        Assert.Equal("model", folder.DefaultDataTypeId);
        Assert.Equal(["page1"], folder.Pages.Select(p => p.PageId));
    }

    [Fact]
    public void A_folder_with_only_a_pdf_layout_needs_a_default_data_type_and_the_layout()
    {
        var app = App(
            ("ui/Task_1/Settings.json", """{ "pages": { "order": [], "pdfLayoutName": "pdf" } }"""),
            ("ui/Task_1/layouts/pdf.json", Layout("")),
            (
                "ui/Task_2/Settings.json",
                """{ "defaultDataType": "model", "pages": { "order": [], "pdfLayoutName": "pdf" } }"""
            )
        );

        var exception = ParseError(app);

        Assert.Contains("ui/Task_1/Settings.json: No defaultDataType is set.", exception.Message);
        Assert.Contains(
            "ui/Task_2/Settings.json: The pdfLayoutName 'pdf' is set, but ui/Task_2/layouts/pdf.json does not exist.",
            exception.Message
        );
    }

    [Fact]
    public void The_pages_are_checked_also_when_the_default_data_type_is_wrong()
    {
        var app = App(
            ("ui/Task_1/Settings.json", """{ "defaultDataType": "Model", "pages": { "order": ["page1"] } }"""),
            ("ui/Task_1/layouts/page1.json", Layout("""{ "id": "t", "type": "Tabs", "tabs": [null] }"""))
        );

        var exception = ParseError(app);

        Assert.Contains("ui/Task_1/Settings.json: The defaultDataType 'Model' is not a data type", exception.Message);
        Assert.Contains("ui/Task_1/layouts/page1.json: ", exception.Message);
    }

    [Fact]
    public void A_custom_receipt_without_a_default_data_type_is_a_warning()
    {
        var parsed = App(
                ("ui/CustomReceipt/Settings.json", """{ "pages": { "order": ["receipt"] } }"""),
                ("ui/CustomReceipt/layouts/receipt.json", Layout("""{ "id": "c", "type": "Paragraph" }"""))
            )
            .Parse();

        var diagnostic = Assert.Single(parsed.Diagnostics);
        Assert.Equal(LogLevel.Warning, diagnostic.Level);
        Assert.Equal(
            "ui/CustomReceipt/Settings.json: No defaultDataType is set, so the custom receipt is never shown; the built-in receipt is shown instead.",
            $"{diagnostic.Path}: {diagnostic.Message}"
        );
        Assert.Empty(parsed.UiFolders);
    }
}
