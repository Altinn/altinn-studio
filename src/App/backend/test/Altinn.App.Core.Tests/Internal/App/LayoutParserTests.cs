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
                """{ "defaultDataType": "model", "pages": { "order": ["page1"] } }""",
                ("page1", Layout("""{ "id": "a", "type": "Dropdown", "optionsId": "x", "secure": "true" }"""))
            ),
            // A tab that is null
            ["Task_2"] = Folder(
                """{ "defaultDataType": "model", "pages": { "order": ["page1"] } }""",
                ("page1", Layout("""{ "id": "t", "type": "Tabs", "tabs": [null] }"""))
            ),
            // The same page twice
            ["Task_3"] = Folder(
                """{ "defaultDataType": "model", "pages": { "order": ["page1", "page1"] } }""",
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
                """{ "defaultDataType": "model", "pages": { "order": ["page1"] } }""",
                ("page1", Layout("""{ "id": "a", "type": "Input" }"""))
            ),
        }.ToImmutableSortedDictionary(StringComparer.Ordinal);
        var files = new AppFiles(_applicationMetadata, ui: new UiFiles(folders: folders));

        var parsed = ParsedAppFiles.Parse(files);

        var folder = Assert.Single(parsed.UiFolders);
        Assert.Equal("model", folder.DefaultDataTypeId);
        Assert.Equal(["page1"], folder.Pages.Select(p => p.PageId));
    }

    [Fact]
    public void A_folder_with_only_a_pdf_layout_needs_a_default_data_type_and_the_layout()
    {
        var folders = new Dictionary<string, UiFolderFiles>
        {
            ["Task_1"] = Folder("""{ "pages": { "order": [], "pdfLayoutName": "pdf" } }""", ("pdf", Layout(""))),
            ["Task_2"] = Folder("""{ "defaultDataType": "model", "pages": { "order": [], "pdfLayoutName": "pdf" } }"""),
        }.ToImmutableSortedDictionary(StringComparer.Ordinal);
        var files = new AppFiles(_applicationMetadata, ui: new UiFiles(folders: folders));

        var exception = Assert.Throws<ApplicationConfigException>(() => ParsedAppFiles.Parse(files));

        Assert.Contains("ui/Task_1/Settings.json: No defaultDataType is set.", exception.Message);
        Assert.Contains(
            "ui/Task_2/Settings.json: The pdfLayoutName 'pdf' is set, but ui/Task_2/layouts/pdf.json does not exist.",
            exception.Message
        );
    }

    [Fact]
    public void The_pages_are_checked_also_when_the_default_data_type_is_wrong()
    {
        var folders = new Dictionary<string, UiFolderFiles>
        {
            ["Task_1"] = Folder(
                """{ "defaultDataType": "Model", "pages": { "order": ["page1"] } }""",
                ("page1", Layout("""{ "id": "t", "type": "Tabs", "tabs": [null] }"""))
            ),
        }.ToImmutableSortedDictionary(StringComparer.Ordinal);
        var files = new AppFiles(_applicationMetadata, ui: new UiFiles(folders: folders));

        var exception = Assert.Throws<ApplicationConfigException>(() => ParsedAppFiles.Parse(files));

        Assert.Contains("ui/Task_1/Settings.json: The defaultDataType 'Model' is not a data type", exception.Message);
        Assert.Contains("ui/Task_1/layouts/page1.json: ", exception.Message);
    }

    private static readonly AppRuntimeValues _evaluatesHiddenAndRequired = new(
        new Dictionary<string, bool>(),
        [],
        "RemoveHiddenData is on",
        "RequiredValidation is on"
    );

    private static ApplicationConfigException ParseError(
        Dictionary<string, UiFolderFiles> folders,
        AppRuntimeValues? runtimeValues = null
    ) =>
        Assert.Throws<ApplicationConfigException>(() =>
            ParsedAppFiles.Parse(
                new AppFiles(
                    _applicationMetadata,
                    ui: new UiFiles(folders: folders.ToImmutableSortedDictionary(StringComparer.Ordinal))
                ),
                runtimeValues
            )
        );

    private static ParsedAppFiles ParseValid(
        Dictionary<string, UiFolderFiles> folders,
        AppRuntimeValues? runtimeValues = null
    ) =>
        ParsedAppFiles.Parse(
            new AppFiles(
                _applicationMetadata,
                ui: new UiFiles(folders: folders.ToImmutableSortedDictionary(StringComparer.Ordinal))
            ),
            runtimeValues
        );

    private const string Settings = """{ "defaultDataType": "model", "pages": { "order": ["page1"] } }""";

    [Fact]
    public void A_function_neither_side_has_is_an_error()
    {
        var error = ParseError(
            new()
            {
                ["Task_1"] = Folder(
                    Settings,
                    ("page1", Layout("""{ "id": "a", "type": "Input", "readOnly": ["nope"] }"""))
                ),
            }
        );

        Assert.Contains(
            "ui/Task_1/layouts/page1.json: Component 'a' uses the function 'nope' in readOnly, which neither the frontend nor the backend has.",
            error.Message
        );
    }

    [Fact]
    public void A_frontend_function_is_an_error_only_where_the_backend_evaluates_it()
    {
        var folders = new Dictionary<string, UiFolderFiles>
        {
            ["Task_1"] = Folder(
                Settings,
                (
                    "page1",
                    Layout(
                        """{ "id": "a", "type": "Input", "hidden": ["displayValue", "b"], "required": ["formatNumber", 1], "readOnly": ["displayValue", "b"] }"""
                    )
                )
            ),
        };

        // Without the settings that evaluate them, and in readOnly, which the backend never evaluates
        ParseValid(folders);

        var error = ParseError(folders, _evaluatesHiddenAndRequired);
        Assert.Contains(
            "Component 'a' uses the function 'displayValue' in hidden, which only the frontend has, but the backend evaluates hidden because RemoveHiddenData is on.",
            error.Message
        );
        Assert.Contains("'formatNumber' in required", error.Message);
        Assert.DoesNotContain("in readOnly", error.Message);
    }

    [Fact]
    public void Bindings_and_components_are_checked_across_the_folder()
    {
        var error = ParseError(
            new()
            {
                ["Task_1"] = Folder(
                    """{ "defaultDataType": "model", "pages": { "order": ["page1", "page2"] } }""",
                    (
                        "page1",
                        Layout(
                            """{ "id": "a", "type": "Input", "dataModelBindings": { "simpleBinding": { "field": "x", "dataType": "other" } } }"""
                        )
                    ),
                    (
                        "page2",
                        Layout(
                            """{ "id": "a", "type": "Input", "hidden": ["dataModel", "y", "missing"] }, { "id": "s", "type": "Subform", "layoutSet": "nowhere" }"""
                        )
                    )
                ),
            }
        );

        Assert.Contains("Component 'a' binds 'simpleBinding' to the data type 'other'", error.Message);
        Assert.Contains(
            "ui/Task_1/layouts/page2.json: The component id 'a' is also used on the page 'page1'.",
            error.Message
        );
        Assert.Contains("Component 'a' uses the data type 'missing' in hidden", error.Message);
        Assert.Contains("Component 's' shows the layout folder 'nowhere', which has no Settings.json.", error.Message);
    }

    [Fact]
    public void What_the_app_runs_with_is_a_warning()
    {
        var parsed = ParseValid(
            new()
            {
                ["Task_1"] = Folder(
                    Settings,
                    ("page1", Layout("""{ "id": "a", "type": "Input" }""")),
                    ("unused", Layout("""{ "id": "b", "type": "Input" }"""))
                ),
                ["CustomReceipt"] = Folder(
                    """{ "pages": { "order": ["receipt"] } }""",
                    ("receipt", Layout("""{ "id": "c", "type": "Paragraph" }"""))
                ),
                ["Task_2"] = new UiFolderFiles(
                    layouts: ImmutableSortedDictionary.CreateRange(
                        StringComparer.Ordinal,
                        [KeyValuePair.Create("page1", (ReadOnlyMemory<byte>)Encoding.UTF8.GetBytes(Layout("")))]
                    )
                ),
            }
        );

        Assert.Equal(
            [
                "ui/CustomReceipt/Settings.json: No defaultDataType is set, so the custom receipt is never shown; the built-in receipt is shown instead.",
                "ui/Task_1/layouts/unused.json: The page is not in pages.order in ui/Task_1/Settings.json, so it is never shown.",
                "ui/Task_2/Settings.json: The folder has layouts but no Settings.json, so the app ignores it.",
            ],
            parsed.Diagnostics.Select(d => $"{d.Path}: {d.Message}")
        );
        Assert.All(parsed.Diagnostics, d => Assert.Equal(Microsoft.Extensions.Logging.LogLevel.Warning, d.Level));
    }
}
