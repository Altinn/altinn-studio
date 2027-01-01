using Altinn.App.Core.Internal.App;
using Microsoft.Extensions.Logging;

namespace Altinn.App.Core.Tests.Internal.App;

public class LayoutParserTests
{
    private const string ApplicationMetadata =
        """{ "id": "ttd/app", "org": "ttd", "dataTypes": [{ "id": "model", "appLogic": { "classRef": "Model" } }] }""";

    private const string Settings = """{ "defaultDataType": "model", "pages": { "order": ["page1"] } }""";

    private static readonly AppRuntimeValues _requiredValidation = new(
        new Dictionary<string, bool>(),
        [],
        RequiredValidation: true
    );

    /// <summary>
    /// An app with a data type with app logic and the given files.
    /// </summary>
    private static TestApp App(params (string Path, string Contents)[] files) =>
        TestApp.Files([(AppFilesLoader.ApplicationMetadataPath, ApplicationMetadata), .. files]);

    private static string Layout(string component) => $$"""{ "data": { "layout": [{{component}}] } }""";

    private static ApplicationConfigException ParseError(TestApp app, AppRuntimeValues? runtimeValues = null) =>
        Assert.Throws<ApplicationConfigException>(() => app.Parse(runtimeValues));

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
    public void A_function_neither_side_has_is_an_error()
    {
        var error = ParseError(
            App(
                ("ui/Task_1/Settings.json", Settings),
                ("ui/Task_1/layouts/page1.json", Layout("""{ "id": "a", "type": "Input", "readOnly": ["nope"] }"""))
            )
        );

        Assert.Contains(
            "ui/Task_1/layouts/page1.json: Component 'a' uses the function 'nope' in readOnly, which neither the frontend nor the backend has.",
            error.Message
        );
    }

    [Fact]
    public void A_frontend_function_is_always_an_error_where_the_backend_evaluates_hidden()
    {
        var error = ParseError(
            App(
                (
                    "ui/Task_1/Settings.json",
                    """{ "defaultDataType": "model", "pages": { "order": ["page1", "page2"] } }"""
                ),
                (
                    "ui/Task_1/layouts/page1.json",
                    Layout(
                        """{ "id": "a", "type": "Input", "hidden": ["displayValue", "b"], "removeWhenHidden": ["formatNumber", 1] }, { "id": "g", "type": "RepeatingGroup", "children": [], "dataModelBindings": { "group": "g" }, "hiddenRow": ["optionLabel", "x", "y"] }"""
                    )
                ),
                (
                    "ui/Task_1/layouts/page2.json",
                    """{ "data": { "hidden": ["_experimentalSelectAndMap", "x"], "layout": [] } }"""
                )
            )
        );

        Assert.Contains(
            "ui/Task_1/layouts/page1.json: Component 'a' uses the function 'displayValue' in hidden, which only the frontend has, but the backend evaluates it too.",
            error.Message
        );
        Assert.Contains("Component 'a' uses the function 'formatNumber' in removeWhenHidden", error.Message);
        Assert.Contains("Component 'g' uses the function 'optionLabel' in hiddenRow", error.Message);
        Assert.Contains(
            "ui/Task_1/layouts/page2.json: The page uses the function '_experimentalSelectAndMap' in hidden",
            error.Message
        );
    }

    [Fact]
    public void A_frontend_function_in_required_is_an_error_only_when_RequiredValidation_is_on()
    {
        var app = App(
            ("ui/Task_1/Settings.json", Settings),
            (
                "ui/Task_1/layouts/page1.json",
                Layout(
                    """{ "id": "a", "type": "Input", "required": ["formatNumber", 1], "readOnly": ["displayValue", "b"] }"""
                )
            )
        );

        // Without RequiredValidation, and in readOnly, which the backend never evaluates
        app.Parse();

        var error = ParseError(app, _requiredValidation);
        Assert.Contains(
            "Component 'a' uses the function 'formatNumber' in required, which only the frontend has, but the backend evaluates it because RequiredValidation is on.",
            error.Message
        );
        Assert.DoesNotContain("in readOnly", error.Message);
    }

    [Fact]
    public void A_frontend_function_in_the_expression_validations_is_an_error()
    {
        var error = ParseError(
            App(
                (
                    "models/model.validation.json",
                    """
                    {
                        "definitions": {
                            "shown": { "message": "msg", "condition": ["displayValue", "a"] }
                        },
                        "validations": {
                            "name": [
                                "shown",
                                { "message": ["linkToPage", "x", "y"], "condition": ["equals", ["value"], "x"] },
                                { "message": "fine", "condition": ["nope"] }
                            ]
                        }
                    }
                    """
                )
            )
        );

        Assert.Equal(
            [
                "models/model.validation.json: A validation of 'name' uses the function 'linkToPage' in message, which only the frontend has, but the backend evaluates the expression validations.",
                "models/model.validation.json: A validation of 'name' uses the function 'nope' in condition, which neither the frontend nor the backend has.",
                "models/model.validation.json: A validation of 'name' uses the function 'value' in condition, which only the frontend has, but the backend evaluates the expression validations.",
                "models/model.validation.json: The definition 'shown' uses the function 'displayValue' in condition, which only the frontend has, but the backend evaluates the expression validations.",
            ],
            error.Problems.Select(p => $"{p.Path}: {p.Message}")
        );
    }

    [Fact]
    public void Expression_validations_with_backend_functions_are_accepted()
    {
        App(
                (
                    "models/model.validation.json",
                    """{ "validations": { "name": [{ "message": "msg", "condition": ["equals", ["dataModel", ["argv", 0]], "x"] }] } }"""
                )
            )
            .Parse(_requiredValidation);
    }

    [Fact]
    public void Bindings_and_components_are_checked_across_the_folder()
    {
        var error = ParseError(
            App(
                (
                    "ui/Task_1/Settings.json",
                    """{ "defaultDataType": "model", "pages": { "order": ["page1", "page2"] } }"""
                ),
                (
                    "ui/Task_1/layouts/page1.json",
                    Layout(
                        """{ "id": "a", "type": "Input", "dataModelBindings": { "simpleBinding": { "field": "x", "dataType": "other" } } }"""
                    )
                ),
                (
                    "ui/Task_1/layouts/page2.json",
                    Layout(
                        """{ "id": "a", "type": "Input", "hidden": ["dataModel", "y", "missing"] }, { "id": "s", "type": "Subform", "layoutSet": "nowhere" }"""
                    )
                )
            )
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
    public void A_page_in_pages_groups_is_shown()
    {
        var parsed = App(
                (
                    "ui/Task_1/Settings.json",
                    """{ "defaultDataType": "model", "pages": { "groups": [{ "order": ["page1", "page2"] }] } }"""
                ),
                ("ui/Task_1/layouts/page1.json", Layout("""{ "id": "a", "type": "Input" }""")),
                ("ui/Task_1/layouts/page2.json", Layout("""{ "id": "b", "type": "Input" }"""))
            )
            .Parse();

        Assert.Empty(parsed.Diagnostics);
    }

    [Fact]
    public void What_the_app_runs_with_is_a_warning()
    {
        var parsed = App(
                ("ui/Task_1/Settings.json", Settings),
                ("ui/Task_1/layouts/page1.json", Layout("""{ "id": "a", "type": "Input" }""")),
                ("ui/Task_1/layouts/unused.json", Layout("""{ "id": "b", "type": "Input" }""")),
                ("ui/CustomReceipt/Settings.json", """{ "pages": { "order": ["receipt"] } }"""),
                ("ui/CustomReceipt/layouts/receipt.json", Layout("""{ "id": "c", "type": "Paragraph" }""")),
                ("ui/Task_2/layouts/page1.json", Layout(""))
            )
            .Parse();

        Assert.Equal(
            [
                "ui/CustomReceipt/Settings.json: No defaultDataType is set, so the custom receipt is never shown; the built-in receipt is shown instead.",
                "ui/Task_1/layouts/unused.json: The page is not in pages.order or pages.groups in ui/Task_1/Settings.json, so it is never shown.",
                "ui/Task_2/Settings.json: The folder has layouts but no Settings.json, so the app ignores it.",
            ],
            parsed.Diagnostics.Select(d => $"{d.Path}: {d.Message}")
        );
        Assert.All(parsed.Diagnostics, d => Assert.Equal(LogLevel.Warning, d.Level));
    }
}
