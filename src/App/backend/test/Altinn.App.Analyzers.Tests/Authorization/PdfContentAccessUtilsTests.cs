using System.Collections.Immutable;
using System.Text;
using Altinn.App.Analyzers.Authorization;
using Altinn.App.Analyzers.Tests.Fixtures;
using Microsoft.CodeAnalysis;

namespace Altinn.App.Analyzers.Tests.Authorization;

public class PdfContentAccessUtilsTests
{
    private const string AppRoot = "/repo/App/";
    private const string RestrictedData = "ALTINNAPP0802";
    private const string AuthContext = "ALTINNAPP0803";

    private const string SecretBinding = """{ "simpleBinding": { "dataType": "secret", "field": "value" } }""";

    [Fact]
    public void Restricted_Data_In_An_Automatic_PDF_Is_A_Warning()
    {
        var diagnostics = Collect(
            Process(PdfTask("PdfTask", "Task_1")),
            Metadata(pdfAction: null),
            UiFolder("Task_1", "model"),
            Layout("Task_1", "Page1", Component("name", "Input", bindings: SecretBinding))
        );

        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal(RestrictedData, diagnostic.Id);
        Assert.Equal(DiagnosticSeverity.Warning, diagnostic.Severity);
        Assert.Equal(AppRoot + "ui/Task_1/layouts/Page1.json", diagnostic.Location.GetLineSpan().Path);
        Assert.Equal(
            "Component 'name' in 'ui/Task_1/layouts/Page1.json' shows data from 'secret', which needs the action "
                + "'secretRead' to read, in the PDF that 'PdfTask' creates. The PDF is stored as 'ref-data-as-pdf', "
                + "which needs no action to read, so everyone who can read the instance's PDFs sees the data. Set "
                + "actionRequiredToRead to 'secretRead' on 'ref-data-as-pdf' in applicationmetadata.json, or leave "
                + "the data out of the PDF.",
            diagnostic.GetMessage()
        );
    }

    [Fact]
    public void A_PDF_Data_Type_That_Needs_The_Same_Action_Is_Valid()
    {
        var diagnostics = Collect(
            Process(PdfTask("PdfTask", "Task_1")),
            Metadata(pdfAction: "secretRead"),
            UiFolder("Task_1", "model"),
            Layout("Task_1", "Page1", Component("name", "Input", bindings: SecretBinding))
        );

        Assert.Empty(diagnostics);
    }

    [Fact]
    public void A_PDF_Data_Type_That_Needs_Another_Action_Is_A_Warning()
    {
        var diagnostics = Collect(
            Process(PdfTask("PdfTask", "Task_1")),
            Metadata(pdfAction: "otherRead"),
            UiFolder("Task_1", "model"),
            Layout("Task_1", "Page1", Component("name", "Input", bindings: SecretBinding))
        );

        Assert.Contains("which needs the action 'otherRead' instead", Assert.Single(diagnostics).GetMessage());
    }

    [Theory]
    [InlineData("""{ "simpleBinding": "value" }""", "secret")]
    [InlineData("""{ "simpleBinding": { "field": "value" } }""", "secret")]
    [InlineData("""{ "simpleBinding": "value" }""", "model")]
    public void Bindings_Without_A_Data_Type_Read_The_Default_Data_Type(string bindings, string defaultDataType)
    {
        var diagnostics = Collect(
            Process(PdfTask("PdfTask", "Task_1")),
            Metadata(pdfAction: null),
            UiFolder("Task_1", defaultDataType),
            Layout("Task_1", "Page1", Component("name", "Input", bindings: bindings))
        );

        Assert.Equal(defaultDataType == "secret" ? 1 : 0, diagnostics.Count);
    }

    [Theory]
    [InlineData("""["dataModel", "value", "secret"]""", true)]
    [InlineData("""["equals", ["dataModel", "value", "secret"], "yes"]""", true)]
    [InlineData("""["dataModel", "value"]""", false)]
    [InlineData("""["dataModel", "value", ["concat", "sec", "ret"]]""", true)]
    [InlineData("""["dataModel", "value", null]""", false)]
    public void DataModel_Expressions_Read_Their_Data_Type(string expression, bool reported)
    {
        var diagnostics = Collect(
            Process(PdfTask("PdfTask", "Task_1")),
            Metadata(pdfAction: null),
            UiFolder("Task_1", "model"),
            Layout(
                "Task_1",
                "Page1",
                $$"""{ "id": "text", "type": "Paragraph", "textResourceBindings": { "title": {{expression}} } }"""
            )
        );

        Assert.Equal(reported ? 1 : 0, diagnostics.Count);
    }

    [Fact]
    public void Upload_Components_Show_The_Attachments_Of_Their_Own_Data_Type()
    {
        var diagnostics = Collect(
            Process(PdfTask("PdfTask", "Task_1")),
            Metadata(pdfAction: null),
            UiFolder("Task_1", "model"),
            Layout("Task_1", "Page1", Component("secret", "FileUpload"))
        );

        Assert.Equal(RestrictedData, Assert.Single(diagnostics).Id);
    }

    [Theory]
    [InlineData("", "otherFile,secretFile")]
    [InlineData(""", "dataTypeIds": []""", "otherFile,secretFile")]
    [InlineData(""", "dataTypeIds": ["include-all"]""", "otherFile,secretFile")]
    [InlineData(""", "dataTypeIds": ["secretFile", "secret", "logicFile", "ref-data-as-pdf"]""", "secretFile")]
    [InlineData(""", "dataTypeIds": ["from-task"]""", "otherFile")]
    public void Attachment_Lists_Show_The_Attachments_The_Frontend_Lists(string dataTypeIds, string expected)
    {
        var diagnostics = Collect(
            Process(PdfTask("PdfTask", "Task_1")),
            Metadata(pdfAction: null),
            UiFolder("Task_1", "model"),
            Layout("Task_1", "Page1", $$"""{ "id": "list", "type": "AttachmentList"{{dataTypeIds}} }""")
        );

        Assert.All(diagnostics, d => Assert.Equal(RestrictedData, d.Id));
        Assert.Equal(expected, string.Join(",", diagnostics.Select(DataTypeId).OrderBy(id => id)));
    }

    [Fact]
    public void Excluded_And_Hidden_Content_Is_Not_In_The_PDF()
    {
        var diagnostics = Collect(
            Process(PdfTask("PdfTask", "Task_1")),
            Metadata(pdfAction: null),
            UiFolder(
                "Task_1",
                "model",
                order: ["Page1", "Page2"],
                excludedPages: ["Page2"],
                excludedComponents: ["excludedGroup"]
            ),
            Layout(
                "Task_1",
                "Page1",
                """{ "id": "excludedGroup", "type": "Group", "children": ["inExcluded"] }""",
                Component("inExcluded", "Input", bindings: SecretBinding),
                """{ "id": "hiddenGroup", "type": "RepeatingGroup", "hidden": true, "children": ["0:inHidden"] }""",
                Component("inHidden", "Input", bindings: SecretBinding),
                Component("shownByExpression", "Input", bindings: SecretBinding, hidden: """["equals", 1, 1]""")
            ),
            Layout("Task_1", "Page2", Component("onExcludedPage", "Input", bindings: SecretBinding)),
            Layout("Task_1", "NotInOrder", Component("notInOrder", "Input", bindings: SecretBinding))
        );

        var diagnostic = Assert.Single(diagnostics);
        Assert.StartsWith("Component 'shownByExpression'", diagnostic.GetMessage());
    }

    [Fact]
    public void A_PDF_Layout_Shows_Only_What_It_Summarizes()
    {
        var diagnostics = Collect(
            Process(PdfTask("PdfTask", "Task_1")),
            Metadata(pdfAction: null),
            UiFolder("Task_1", "model", order: ["Page1", "Page2"]),
            Layout(
                "Task_1",
                "Page1",
                """{ "id": "group", "type": "Group", "children": ["inGroup"] }""",
                Component("inGroup", "Input", bindings: SecretBinding),
                Component("notSummarized", "Input", bindings: SecretBinding)
            ),
            Layout("Task_1", "Page2", Component("onPage2", "Input", bindings: SecretBinding)),
            UiFolder("PdfTask", null, pdfLayoutName: "Pdf"),
            Layout(
                "PdfTask",
                "Pdf",
                """{ "id": "summary1", "type": "Summary2", "target": { "type": "component", "id": "group", "taskId": "Task_1" } }""",
                """{ "id": "summary2", "type": "Summary2", "target": { "type": "page", "id": "Page2", "taskId": "Task_1" } }"""
            )
        );

        Assert.Equal(["inGroup", "onPage2"], diagnostics.Select(ComponentId).OrderBy(id => id));
    }

    [Fact]
    public void A_Summary2_Of_A_Whole_Task_Shows_All_Its_Pages_Without_Excluded_Components()
    {
        var diagnostics = Collect(
            Process(PdfTask("PdfTask", "Task_1")),
            Metadata(pdfAction: null),
            UiFolder("Task_1", "model", order: ["Page1", "Page2"], excludedComponents: ["excluded"]),
            Layout("Task_1", "Page1", Component("excluded", "Input", bindings: SecretBinding)),
            Layout("Task_1", "Page2", Component("shown", "Input", bindings: SecretBinding)),
            UiFolder("PdfTask", null, pdfLayoutName: "Pdf"),
            Layout(
                "PdfTask",
                "Pdf",
                """{ "id": "summary", "type": "Summary2", "target": { "type": "layoutSet", "taskId": "Task_1" } }"""
            )
        );

        Assert.Equal("shown", ComponentId(Assert.Single(diagnostics)));
    }

    [Fact]
    public void The_Automatic_PDF_Shows_Nothing_For_A_Summary2_Of_Its_Own_Task()
    {
        var diagnostics = Collect(
            Process(PdfTask("PdfTask", "Task_1")),
            Metadata(pdfAction: null),
            UiFolder("Task_1", "model", order: ["Page1", "Page2"], excludedPages: ["Page2"]),
            Layout(
                "Task_1",
                "Page1",
                """{ "id": "summary", "type": "Summary2", "target": { "type": "page", "id": "Page2" } }"""
            ),
            Layout("Task_1", "Page2", Component("secretField", "Input", bindings: SecretBinding))
        );

        Assert.Empty(diagnostics);
    }

    [Fact]
    public void Subforms_Show_Their_Own_UI_Folder()
    {
        var diagnostics = Collect(
            Process(PdfTask("PdfTask", "Task_1"), SubformPdfTask("SubformPdf", "subform")),
            Metadata(pdfAction: null),
            UiFolder("Task_1", "model"),
            Layout("Task_1", "Page1", """{ "id": "entries", "type": "Subform", "layoutSet": "subform" }"""),
            UiFolder("subform", "secret"),
            Layout("subform", "Page1", Component("entry", "Input", bindings: """{ "simpleBinding": "value" }"""))
        );

        // Reported once, although both PDFs show it.
        var diagnostic = Assert.Single(diagnostics);
        Assert.Contains("in the PDF that 'PdfTask' creates", diagnostic.GetMessage());
    }

    [Fact]
    public void AuthContext_In_A_PDF_Is_A_Warning()
    {
        var diagnostics = Collect(
            Process(PdfTask("PdfTask", "Task_1")),
            Metadata(pdfAction: null),
            UiFolder("Task_1", "model", order: ["Page1", "Page2"]),
            Layout("Task_1", "Page1", Component("signed", "Paragraph", hidden: """["not", ["authContext", "sign"]]""")),
            PageLayout("Task_1", "Page2", hidden: """["authContext", "write"]""")
        );

        Assert.Equal(2, diagnostics.Count);
        Assert.All(diagnostics, d => Assert.Equal(AuthContext, d.Id));
        Assert.Equal(
            "Component 'signed' in 'ui/Task_1/layouts/Page1.json' uses [\"authContext\", \"sign\"] in the PDF that "
                + "'PdfTask' creates. The app creates PDFs as the service owner, so the expression gives the service "
                + "owner's answer, not the answer for the user who moved the process on. Base it on the form data or "
                + "the process instead, or leave it out of the PDF.",
            diagnostics[0].GetMessage()
        );
        Assert.StartsWith(
            "The page in 'ui/Task_1/layouts/Page2.json' uses [\"authContext\", \"write\"]",
            diagnostics[1].GetMessage()
        );
    }

    [Fact]
    public void AuthContext_In_The_PDF_Heading_Setting_Is_A_Warning()
    {
        var diagnostics = Collect(
            Process(PdfTask("PdfTask", "Task_1")),
            Metadata(pdfAction: null),
            UiFolder("Task_1", "model"),
            Layout("Task_1", "Page1"),
            UiFolder("PdfTask", null, hideAppNameInPdf: """["authContext", "write"]""")
        );

        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal(AuthContext, diagnostic.Id);
        Assert.StartsWith(
            "hideAppNameInPdf in 'ui/PdfTask/Settings.json' uses [\"authContext\", \"write\"]",
            diagnostic.GetMessage()
        );
    }

    [Fact]
    public void Content_No_PDF_Shows_Is_Not_Checked()
    {
        var diagnostics = Collect(
            Process(PdfTask("PdfTask")),
            Metadata(pdfAction: null),
            UiFolder("Task_1", "model"),
            Layout(
                "Task_1",
                "Page1",
                Component("name", "Input", bindings: SecretBinding, hidden: """["authContext", "sign"]""")
            ),
            UiFolder("PdfTask", null, pdfLayoutName: "Pdf"),
            Layout("PdfTask", "Pdf", """{ "id": "title", "type": "Paragraph" }""")
        );

        Assert.Empty(diagnostics);
    }

    private static string ComponentId(Diagnostic diagnostic)
    {
        var message = diagnostic.GetMessage();
        var start = message.IndexOf('\'') + 1;
        return message.Substring(start, message.IndexOf('\'', start) - start);
    }

    [Theory]
    [InlineData(null, true)]
    [InlineData("null", true)]
    [InlineData("false", false)]
    public void AuthContext_In_The_App_Level_Heading_Setting_Is_A_Warning(string? folderSetting, bool reported)
    {
        var diagnostics = Collect(
            Process(PdfTask("PdfTask", "Task_1")),
            Metadata(pdfAction: null),
            UiFolder("Task_1", "model"),
            Layout("Task_1", "Page1"),
            UiFolder("PdfTask", null, hideAppNameInPdf: folderSetting),
            new InMemoryAdditionalText(
                AppRoot + "ui/Settings.json",
                """{ "hideAppNameInPdf": ["authContext", "write"] }"""
            )
        );

        if (reported)
        {
            Assert.StartsWith(
                "hideAppNameInPdf in 'ui/Settings.json' uses [\"authContext\", \"write\"]",
                Assert.Single(diagnostics).GetMessage()
            );
        }
        else
        {
            Assert.Empty(diagnostics);
        }
    }

    [Theory]
    [InlineData("excludedPage")]
    [InlineData("excludedComponent")]
    [InlineData("hidden")]
    public void The_Automatic_PDF_Shows_Every_Top_Level_Subform(string how)
    {
        var subform =
            how == "hidden"
                ? """{ "id": "entries", "type": "Subform", "layoutSet": "subform", "hidden": true }"""
                : """{ "id": "entries", "type": "Subform", "layoutSet": "subform" }""";
        var diagnostics = Collect(
            Process(PdfTask("PdfTask", "Task_1")),
            Metadata(pdfAction: null),
            UiFolder(
                "Task_1",
                "model",
                order: ["Page1", "Page2"],
                excludedPages: how == "excludedPage" ? ["Page2"] : null,
                excludedComponents: how == "excludedComponent" ? ["entries"] : null
            ),
            Layout("Task_1", "Page1"),
            Layout("Task_1", "Page2", subform),
            UiFolder("subform", "secret"),
            Layout("subform", "Page1", Component("entry", "Input", bindings: """{ "simpleBinding": "value" }"""))
        );

        Assert.Equal("entry", ComponentId(Assert.Single(diagnostics)));
    }

    [Theory]
    [InlineData("nested")]
    [InlineData("group")]
    public void Excluded_Components_Are_Left_Out_At_Any_Depth(string excluded)
    {
        var diagnostics = Collect(
            Process(PdfTask("PdfTask", "Task_1")),
            Metadata(pdfAction: null),
            UiFolder("Task_1", "model", excludedComponents: [excluded]),
            Layout(
                "Task_1",
                "Page1",
                """{ "id": "group", "type": "Group", "children": ["nested"] }""",
                Component("nested", "Input", bindings: SecretBinding)
            )
        );

        Assert.Empty(diagnostics);
    }

    [Fact]
    public void A_PDF_Layout_Leaves_Out_Its_Own_Excluded_Components()
    {
        var diagnostics = Collect(
            Process(PdfTask("PdfTask")),
            Metadata(pdfAction: null),
            UiFolder("PdfTask", "model", pdfLayoutName: "Pdf", excludedComponents: ["excluded"]),
            Layout(
                "PdfTask",
                "Pdf",
                Component("excluded", "Input", bindings: SecretBinding),
                Component("shown", "Input", bindings: SecretBinding)
            )
        );

        Assert.Equal("shown", ComponentId(Assert.Single(diagnostics)));
    }

    [Fact]
    public void The_Automatic_PDF_Leaves_Out_Buttons_And_Old_Summaries()
    {
        var diagnostics = Collect(
            Process(PdfTask("PdfTask", "Task_1")),
            Metadata(pdfAction: null),
            UiFolder("Task_1", "model", order: ["Page1", "Page2"], excludedPages: ["Page2"]),
            Layout(
                "Task_1",
                "Page1",
                """{ "id": "buttons", "type": "ButtonGroup", "children": ["button"], "hidden": ["authContext", "write"] }""",
                """{ "id": "button", "type": "Button", "hidden": ["authContext", "write"] }""",
                """{ "id": "summary", "type": "Summary", "componentRef": "onPage2" }"""
            ),
            Layout("Task_1", "Page2", Component("onPage2", "Input", bindings: SecretBinding))
        );

        Assert.Empty(diagnostics);
    }

    [Theory]
    [InlineData("dataModel.secret", "model")]
    [InlineData("dataModel.default", "secret")]
    public void Texts_Show_The_Data_Their_Variables_Read(string dataSource, string defaultDataType)
    {
        var diagnostics = Collect(
            Process(PdfTask("PdfTask", "Task_1")),
            Metadata(pdfAction: null),
            UiFolder("Task_1", defaultDataType),
            Layout(
                "Task_1",
                "Page1",
                """{ "id": "text", "type": "Paragraph", "textResourceBindings": { "title": ["if", true, "secret.text", "else", "plain"] } }"""
            ),
            new InMemoryAdditionalText(
                AppRoot + "config/texts/resource.nb.json",
                $$"""
                {
                  "language": "nb",
                  "resources": [
                    { "id": "secret.text", "value": "{0}", "variables": [{ "key": "value", "dataSource": "{{dataSource}}" }] },
                    { "id": "plain", "value": "Plain" }
                  ]
                }
                """
            )
        );

        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal("text", ComponentId(diagnostic));
        Assert.Equal("secret", DataTypeId(diagnostic));
    }

    [Theory]
    [InlineData("""{ "componentId": "secretField", "hidden": true }""", false)]
    [InlineData("""{ "componentType": "Input", "hidden": true }""", false)]
    [InlineData("""{ "pageId": "Page1", "hidden": true }""", false)]
    [InlineData("""{ "componentId": "group", "hidden": true }""", false)]
    [InlineData("""{ "componentId": "secretField", "hidden": false }""", true)]
    [InlineData(
        """{ "componentType": "Input", "hidden": true }, { "componentId": "secretField", "hidden": false }""",
        true
    )]
    [InlineData("""{ "componentType": "Input", "hidden": true }, { "componentId": "secretField" }""", false)]
    [InlineData("""{ "componentId": "secretField" }, { "componentId": "secretField", "hidden": true }""", true)]
    [InlineData("""{ "pageId": "Page1", "hidden": false }, { "pageId": "Page1", "hidden": true }""", true)]
    public void A_Summary2_Leaves_Out_What_Its_Overrides_Hide(string @override, bool reported)
    {
        var diagnostics = Collect(
            Process(PdfTask("PdfTask", "Task_1")),
            Metadata(pdfAction: null),
            UiFolder("Task_1", "model"),
            Layout(
                "Task_1",
                "Page1",
                """{ "id": "group", "type": "Group", "children": ["secretField"] }""",
                Component("secretField", "Input", bindings: SecretBinding)
            ),
            UiFolder("PdfTask", null, pdfLayoutName: "Pdf"),
            Layout(
                "PdfTask",
                "Pdf",
                $$"""{ "id": "summary", "type": "Summary2", "target": { "type": "layoutSet", "taskId": "Task_1" }, "overrides": [{{@override}}] }"""
            )
        );

        Assert.Equal(reported ? 1 : 0, diagnostics.Count);
    }

    [Fact]
    public void A_Summary2_Shows_Nothing_For_Components_Without_A_Summary()
    {
        var diagnostics = Collect(
            Process(PdfTask("PdfTask", "Task_1")),
            Metadata(pdfAction: null),
            UiFolder("Task_1", "model", order: ["Page1"]),
            Layout(
                "Task_1",
                "Page1",
                """{ "id": "buttons", "type": "ButtonGroup", "children": ["button"], "hidden": ["authContext", "write"] }""",
                """{ "id": "button", "type": "Button", "hidden": ["authContext", "write"] }""",
                """{ "id": "nested", "type": "Summary2", "target": { "type": "page", "id": "Other" } }"""
            ),
            Layout("Task_1", "Other", Component("secretField", "Input", bindings: SecretBinding)),
            UiFolder("PdfTask", null, pdfLayoutName: "Pdf"),
            Layout(
                "PdfTask",
                "Pdf",
                """{ "id": "summary", "type": "Summary2", "target": { "type": "page", "id": "Page1", "taskId": "Task_1" } }"""
            )
        );

        Assert.Empty(diagnostics);
    }

    [Fact]
    public void A_Component_A_Summary2_Hides_Is_Still_Shown_By_Another()
    {
        var diagnostics = Collect(
            Process(PdfTask("PdfTask", "Task_1")),
            Metadata(pdfAction: null),
            UiFolder("Task_1", "model"),
            Layout("Task_1", "Page1", Component("secretField", "Input", bindings: SecretBinding)),
            UiFolder("PdfTask", null, pdfLayoutName: "Pdf"),
            Layout(
                "PdfTask",
                "Pdf",
                """{ "id": "hiding", "type": "Summary2", "target": { "taskId": "Task_1" }, "overrides": [{ "componentId": "secretField", "hidden": true }] }""",
                """{ "id": "showing", "type": "Summary2", "target": { "taskId": "Task_1" } }"""
            )
        );

        Assert.Equal("secretField", ComponentId(Assert.Single(diagnostics)));
    }

    [Fact]
    public void Texts_Follow_Texts_That_Name_Other_Texts()
    {
        var diagnostics = Collect(
            Process(PdfTask("PdfTask", "Task_1")),
            Metadata(pdfAction: null),
            UiFolder("Task_1", "model"),
            Layout(
                "Task_1",
                "Page1",
                """{ "id": "text", "type": "Paragraph", "textResourceBindings": { "title": "alias" } }"""
            ),
            Texts(
                """{ "id": "alias", "value": "secret.text" }""",
                """{ "id": "secret.text", "value": "{0}", "variables": [{ "key": "value", "dataSource": "dataModel.secret" }] }"""
            )
        );

        Assert.Equal("secret", DataTypeId(Assert.Single(diagnostics)));
    }

    [Theory]
    [InlineData("""["text", ["concat", "secret.", "text"]]""")]
    [InlineData("""["concat", "secret.", "text"]""")]
    public void Texts_Named_By_Constant_Expressions_Show_Their_Data(string title)
    {
        var diagnostics = Collect(
            Process(PdfTask("PdfTask", "Task_1")),
            Metadata(pdfAction: null),
            UiFolder("Task_1", "model"),
            Layout(
                "Task_1",
                "Page1",
                $$"""{ "id": "text", "type": "Paragraph", "textResourceBindings": { "title": {{title}} } }"""
            ),
            Texts(
                """{ "id": "secret.text", "value": "{0}", "variables": [{ "key": "value", "dataSource": "dataModel.secret" }] }"""
            )
        );

        Assert.Equal("secret", DataTypeId(Assert.Single(diagnostics)));
    }

    [Fact]
    public void Only_Text_Properties_Name_Texts()
    {
        var diagnostics = Collect(
            Process(PdfTask("PdfTask", "Task_1")),
            Metadata(pdfAction: null),
            UiFolder("Task_1", "model"),
            Layout(
                "Task_1",
                "Page1",
                Component("secret.text", "Input", bindings: """{ "simpleBinding": "secret.text" }""")
            ),
            Texts(
                """{ "id": "secret.text", "value": "{0}", "variables": [{ "key": "value", "dataSource": "dataModel.secret" }] }"""
            )
        );

        Assert.Empty(diagnostics);
    }

    [Theory]
    [InlineData("entryDisplayName", """["dataModel", "value"]""", "automatic", true)]
    [InlineData("entryDisplayName", """["dataModel", "value"]""", "page", false)]
    [InlineData(
        "tableColumns",
        """[{ "headerContent": "header", "cellContent": { "query": "value" } }]""",
        "page",
        true
    )]
    [InlineData(
        "tableColumns",
        """[{ "headerContent": "header", "cellContent": { "value": ["dataModel", "value"] } }]""",
        "page",
        true
    )]
    [InlineData(
        "tableColumns",
        """[{ "headerContent": "header", "cellContent": { "query": "value" } }]""",
        "automatic",
        false
    )]
    [InlineData("hidden", """["dataModel", "value"]""", "automatic", false)]
    public void A_Subform_Reads_Each_Entry_For_What_The_PDF_Shows(
        string property,
        string value,
        string view,
        bool readsEntry
    )
    {
        var subform = $$"""{ "id": "entries", "type": "Subform", "layoutSet": "subform", "{{property}}": {{value}} }""";
        var diagnostics = Collect(
            Process(PdfTask("PdfTask", "Task_1")),
            Metadata(pdfAction: null),
            UiFolder("Task_1", "model"),
            Layout("Task_1", "Page1", view == "automatic" ? subform : ""),
            UiFolder("PdfTask", "model", pdfLayoutName: view == "page" ? "Pdf" : null),
            Layout("PdfTask", "Pdf", view == "page" ? subform : ""),
            UiFolder("subform", "secret"),
            Layout("subform", "Page1")
        );

        if (readsEntry)
        {
            var diagnostic = Assert.Single(diagnostics);
            Assert.Equal("entries", ComponentId(diagnostic));
            Assert.Equal("secret", DataTypeId(diagnostic));
        }
        else
        {
            Assert.Empty(diagnostics);
        }
    }

    [Theory]
    [InlineData("automatic", """ "entryDisplayName": ["text", "secret.text"] """)]
    [InlineData("automatic", """ "entryDisplayName": ["text", ["concat", "secret.", "text"]] """)]
    [InlineData(
        "page",
        """ "tableColumns": [{ "headerContent": "header", "cellContent": { "query": "value", "default": "secret.text" } }] """
    )]
    public void A_Subform_Shows_The_Texts_Of_Its_Name_And_Columns(string view, string property)
    {
        var subform = $$"""{ "id": "entries", "type": "Subform", "layoutSet": "subform", {{property}} }""";
        var diagnostics = Collect(
            Process(PdfTask("PdfTask", "Task_1")),
            Metadata(pdfAction: null),
            UiFolder("Task_1", "model"),
            Layout("Task_1", "Page1", view == "automatic" ? subform : ""),
            UiFolder("PdfTask", "model", pdfLayoutName: view == "page" ? "Pdf" : null),
            Layout("PdfTask", "Pdf", view == "page" ? subform : ""),
            UiFolder("subform", "model"),
            Layout("subform", "Page1"),
            Texts(
                """{ "id": "secret.text", "value": "{0}", "variables": [{ "key": "value", "dataSource": "dataModel.secret" }] }"""
            )
        );

        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal("entries", ComponentId(diagnostic));
        Assert.Equal("secret", DataTypeId(diagnostic));
    }

    [Theory]
    [InlineData("page", false)]
    [InlineData("table", false)]
    [InlineData("summary", true)]
    public void A_Subform_Shown_As_A_Table_Shows_Only_Its_Columns(string how, bool showsEntries)
    {
        const string subform = """{ "id": "entries", "type": "Subform", "layoutSet": "subform" }""";
        var overrides = how == "table" ? """, "overrides": [{ "componentId": "entries", "display": "table" }]""" : "";
        var diagnostics = Collect(
            Process(PdfTask("PdfTask", "Task_1")),
            Metadata(pdfAction: null),
            UiFolder("Task_1", "model"),
            Layout("Task_1", "Page1", subform),
            UiFolder("subform", "secret"),
            Layout("subform", "Page1", Component("entry", "Input", bindings: """{ "simpleBinding": "value" }""")),
            UiFolder("PdfTask", null, pdfLayoutName: "Pdf"),
            Layout(
                "PdfTask",
                "Pdf",
                how == "page"
                    ? subform
                    : $$"""{ "id": "summary", "type": "Summary2", "target": { "taskId": "Task_1" }{{overrides}} }"""
            )
        );

        if (showsEntries)
        {
            Assert.Equal("entry", ComponentId(Assert.Single(diagnostics)));
        }
        else
        {
            Assert.Empty(diagnostics);
        }
    }

    [Theory]
    [InlineData("automatic", """ "entryDisplayName": ["text", "entry.text"] """, true)]
    [InlineData(
        "page",
        """ "tableColumns": [{ "headerContent": "h", "cellContent": { "value": ["text", "entry.text"] } }] """,
        true
    )]
    [InlineData(
        "page",
        """ "tableColumns": [{ "headerContent": "entry.text", "cellContent": { "default": "entry.text" } }] """,
        false
    )]
    public void Texts_In_A_Subform_Name_Or_Cell_Value_Read_The_Entry(string view, string property, bool readsEntry)
    {
        var subform = $$"""{ "id": "entries", "type": "Subform", "layoutSet": "subform", {{property}} }""";
        var diagnostics = Collect(
            Process(PdfTask("PdfTask", "Task_1")),
            Metadata(pdfAction: null),
            UiFolder("Task_1", "model"),
            Layout("Task_1", "Page1", view == "automatic" ? subform : ""),
            UiFolder("PdfTask", "model", pdfLayoutName: view == "page" ? "Pdf" : null),
            Layout("PdfTask", "Pdf", view == "page" ? subform : ""),
            UiFolder("subform", "secret"),
            Layout("subform", "Page1"),
            Texts(
                """{ "id": "entry.text", "value": "{0}", "variables": [{ "key": "value", "dataSource": "dataModel.default" }] }"""
            )
        );

        if (readsEntry)
        {
            var diagnostic = Assert.Single(diagnostics);
            Assert.Equal("entries", ComponentId(diagnostic));
            Assert.Equal("secret", DataTypeId(diagnostic));
        }
        else
        {
            Assert.Empty(diagnostics);
        }
    }

    [Fact]
    public void A_Legacy_Summary_Of_A_Subform_Shows_Only_Its_Columns()
    {
        var diagnostics = Collect(
            Process(PdfTask("PdfTask")),
            Metadata(pdfAction: null),
            UiFolder("PdfTask", "model", pdfLayoutName: "Pdf"),
            Layout(
                "PdfTask",
                "Page1",
                """{ "id": "entries", "type": "Subform", "layoutSet": "subform", "tableColumns": [{ "headerContent": "h", "cellContent": { "query": "value" } }] }"""
            ),
            Layout("PdfTask", "Pdf", """{ "id": "summary", "type": "Summary", "componentRef": "entries" }"""),
            UiFolder("subform", "secret"),
            Layout("subform", "Page1", Component("entry", "Input", bindings: """{ "simpleBinding": "value" }"""))
        );

        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal("entries", ComponentId(diagnostic));
        Assert.Equal("secret", DataTypeId(diagnostic));
    }

    [Fact]
    public void A_Summary2_Hides_Components_In_The_Subform_Entries_It_Shows()
    {
        var diagnostics = Collect(
            Process(PdfTask("PdfTask", "Task_1")),
            Metadata(pdfAction: null),
            UiFolder("Task_1", "model"),
            Layout("Task_1", "Page1", """{ "id": "entries", "type": "Subform", "layoutSet": "subform" }"""),
            UiFolder("subform", "secret"),
            Layout("subform", "Page1", Component("entry", "Input", bindings: """{ "simpleBinding": "value" }""")),
            UiFolder("PdfTask", null, pdfLayoutName: "Pdf"),
            Layout(
                "PdfTask",
                "Pdf",
                """{ "id": "summary", "type": "Summary2", "target": { "taskId": "Task_1" }, "overrides": [{ "componentId": "entry", "hidden": true }] }"""
            )
        );

        Assert.Empty(diagnostics);
    }

    [Fact]
    public void The_Automatic_PDF_Shows_The_Pages_Of_Page_Groups()
    {
        var diagnostics = Collect(
            Process(PdfTask("PdfTask", "Task_1")),
            Metadata(pdfAction: null),
            new InMemoryAdditionalText(
                AppRoot + "ui/Task_1/Settings.json",
                """{ "defaultDataType": "model", "pages": { "groups": [{ "order": ["Page1"] }, { "order": ["Page2"] }] } }"""
            ),
            Layout("Task_1", "Page1"),
            Layout("Task_1", "Page2", Component("secretField", "Input", bindings: SecretBinding)),
            Layout("Task_1", "Unlisted", Component("unlisted", "Input", bindings: SecretBinding))
        );

        Assert.Equal("secretField", ComponentId(Assert.Single(diagnostics)));
    }

    [Theory]
    [InlineData("tabs")]
    [InlineData("summary")]
    public void Tab_Titles_And_Empty_Field_Texts_Show_Their_Data(string componentId)
    {
        var diagnostics = Collect(
            Process(PdfTask("PdfTask", "Task_1")),
            Metadata(pdfAction: null),
            UiFolder("Task_1", "model"),
            Layout(
                "Task_1",
                "Page1",
                """{ "id": "tabs", "type": "Tabs", "tabs": [{ "id": "tab", "title": "secret.text", "children": ["field"] }] }""",
                Component("field", "Input", bindings: """{ "simpleBinding": "value" }""")
            ),
            UiFolder("PdfTask", null, pdfLayoutName: "Pdf"),
            Layout(
                "PdfTask",
                "Pdf",
                """{ "id": "tabsSummary", "type": "Summary2", "target": { "type": "component", "id": "tabs", "taskId": "Task_1" } }""",
                """{ "id": "summary", "type": "Summary2", "target": { "type": "component", "id": "field", "taskId": "Task_1" }, "overrides": [{ "componentId": "field", "emptyFieldText": "secret.text" }] }"""
            ),
            Texts(
                """{ "id": "secret.text", "value": "{0}", "variables": [{ "key": "value", "dataSource": "dataModel.secret" }] }"""
            )
        );

        Assert.Contains(diagnostics, diagnostic => ComponentId(diagnostic) == componentId);
    }

    [Theory]
    [InlineData("Task_1", true)]
    [InlineData(null, false)]
    public void Override_Texts_Read_The_Default_Data_Type_Of_The_Task_A_Summary2_Shows(string? taskId, bool reported)
    {
        var target = taskId is null
            ? """{ "type": "component", "id": "field" }"""
            : $$"""{ "type": "component", "id": "field", "taskId": "{{taskId}}" }""";
        var diagnostics = Collect(
            Process(PdfTask("PdfTask")),
            Metadata(pdfAction: null),
            UiFolder("Task_1", "secret"),
            Layout(
                "Task_1",
                "Page1",
                Component(
                    "field",
                    "Input",
                    bindings: """{ "simpleBinding": { "dataType": "model", "field": "value" } }"""
                )
            ),
            UiFolder("PdfTask", "model", order: ["Page1"], pdfLayoutName: "Pdf"),
            Layout("PdfTask", "Page1", Component("field", "Input", bindings: """{ "simpleBinding": "value" }""")),
            Layout(
                "PdfTask",
                "Pdf",
                $$"""{ "id": "summary", "type": "Summary2", "target": {{target}}, "overrides": [{ "componentId": "field", "emptyFieldText": "default.text" }] }"""
            ),
            Texts(
                """{ "id": "default.text", "value": "{0}", "variables": [{ "key": "value", "dataSource": "dataModel.default" }] }"""
            )
        );

        Assert.Equal(reported ? 1 : 0, diagnostics.Count(diagnostic => DataTypeId(diagnostic) == "secret"));
    }

    [Theory]
    [InlineData("""{ "componentType": "Input", "emptyFieldText": "default.text" }""", true)]
    [InlineData("""{ "componentId": "entry", "emptyFieldText": "default.text" }""", true)]
    [InlineData("""{ "componentId": "field", "emptyFieldText": "default.text" }""", false)]
    public void Override_Texts_Read_The_Subform_Entry_They_Render_In(string @override, bool reported)
    {
        var diagnostics = Collect(
            Process(PdfTask("PdfTask", "Task_1")),
            Metadata(pdfAction: null),
            UiFolder("Task_1", "model"),
            Layout(
                "Task_1",
                "Page1",
                Component("field", "Input", bindings: """{ "simpleBinding": "value" }"""),
                """{ "id": "entries", "type": "Subform", "layoutSet": "subform" }"""
            ),
            UiFolder("subform", "secret"),
            Layout(
                "subform",
                "Page1",
                Component(
                    "entry",
                    "Input",
                    bindings: """{ "simpleBinding": { "dataType": "model", "field": "value" } }"""
                )
            ),
            UiFolder("PdfTask", null, pdfLayoutName: "Pdf"),
            Layout(
                "PdfTask",
                "Pdf",
                $$"""{ "id": "summary", "type": "Summary2", "target": { "taskId": "Task_1" }, "overrides": [{{@override}}] }"""
            ),
            Texts(
                """{ "id": "default.text", "value": "{0}", "variables": [{ "key": "value", "dataSource": "dataModel.default" }] }"""
            )
        );

        Assert.Equal(
            reported,
            diagnostics.Any(diagnostic => ComponentId(diagnostic) == "summary" && DataTypeId(diagnostic) == "secret")
        );
    }

    [Theory]
    [InlineData("automatic", "true", false)]
    [InlineData("component", "true", false)]
    [InlineData("page", "true", false)]
    [InlineData("legacy", "true", false)]
    [InlineData("automatic", """["equals", 1, 1]""", true)]
    [InlineData("legacy", """["equals", 1, 1]""", true)]
    public void Components_On_A_Hidden_Page_Are_Not_In_The_PDF(string how, string hidden, bool reported)
    {
        var target = how switch
        {
            "component" => """{ "type": "component", "id": "secretField", "taskId": "Task_1" }""",
            _ => """{ "type": "page", "id": "Page1", "taskId": "Task_1" }""",
        };
        var diagnostics = how switch
        {
            "automatic" => Collect(
                Process(PdfTask("PdfTask", "Task_1")),
                Metadata(pdfAction: null),
                UiFolder("Task_1", "model"),
                PageLayout("Task_1", "Page1", hidden, Component("secretField", "Input", bindings: SecretBinding))
            ),
            "legacy" => Collect(
                Process(PdfTask("PdfTask")),
                Metadata(pdfAction: null),
                UiFolder("PdfTask", "model", pdfLayoutName: "Pdf"),
                PageLayout("PdfTask", "Page1", hidden, Component("secretField", "Input", bindings: SecretBinding)),
                Layout("PdfTask", "Pdf", """{ "id": "summary", "type": "Summary", "componentRef": "secretField" }""")
            ),
            _ => Collect(
                Process(PdfTask("PdfTask", "Task_1")),
                Metadata(pdfAction: null),
                UiFolder("Task_1", "model"),
                PageLayout("Task_1", "Page1", hidden, Component("secretField", "Input", bindings: SecretBinding)),
                UiFolder("PdfTask", null, pdfLayoutName: "Pdf"),
                Layout("PdfTask", "Pdf", $$"""{ "id": "summary", "type": "Summary2", "target": {{target}} }""")
            ),
        };

        Assert.Equal(reported ? 1 : 0, diagnostics.Count);
    }

    [Theory]
    [InlineData("field")]
    [InlineData("inner")]
    public void A_Legacy_Summary_Leaves_Out_The_Children_It_Excludes(string excluded)
    {
        var diagnostics = Collect(
            Process(PdfTask("PdfTask")),
            Metadata(pdfAction: null),
            UiFolder("PdfTask", "model", pdfLayoutName: "Pdf"),
            Layout(
                "PdfTask",
                "Page1",
                """{ "id": "group", "type": "Group", "children": ["inner", "other"] }""",
                """{ "id": "inner", "type": "Group", "children": ["field"] }""",
                Component("field", "Input", bindings: SecretBinding),
                Component("other", "Input", bindings: SecretBinding)
            ),
            Layout(
                "PdfTask",
                "Pdf",
                $$"""{ "id": "summary", "type": "Summary", "componentRef": "group", "excludedChildren": ["{{excluded}}"] }"""
            )
        );

        Assert.Equal("other", ComponentId(Assert.Single(diagnostics)));
    }

    private static AdditionalText Texts(params string[] resources) =>
        new InMemoryAdditionalText(
            AppRoot + "config/texts/resource.nb.json",
            $$"""{ "language": "nb", "resources": [{{string.Join(", ", resources)}}] }"""
        );

    private static string DataTypeId(Diagnostic diagnostic)
    {
        const string marker = "shows data from '";
        var message = diagnostic.GetMessage();
        var start = message.IndexOf(marker, StringComparison.Ordinal) + marker.Length;
        return message.Substring(start, message.IndexOf('\'', start) - start);
    }

    private static List<Diagnostic> Collect(string process, params AdditionalText[] files)
    {
        var all = ImmutableArray.CreateBuilder<AdditionalText>();
        all.Add(new InMemoryAdditionalText(AppRoot + "config/process/process.bpmn", process));
        all.AddRange(files);

        var diagnostics = new List<Diagnostic>();
        PdfContentAccessUtils.CollectDiagnostics(all.ToImmutable(), CancellationToken.None, diagnostics);
        return diagnostics
            .OrderBy(d => d.Location.GetLineSpan().Path)
            .ThenBy(d => d.Location.SourceSpan.Start)
            .ToList();
    }

    private static AdditionalText Metadata(string? pdfAction) =>
        new InMemoryAdditionalText(
            AppRoot + "config/applicationmetadata.json",
            $$"""
            {
              "id": "ttd/app",
              "org": "ttd",
              "dataTypes": [
                { "id": "model", "appLogic": { "classRef": "App.Models.Model" } },
                { "id": "secret", "appLogic": { "classRef": "App.Models.Secret" }, "actionRequiredToRead": "secretRead" },
                { "id": "secretFile", "actionRequiredToRead": "secretRead" },
                { "id": "otherFile", "actionRequiredToRead": "otherRead", "taskIds": ["PdfTask"] },
                { "id": "ownedFile", "actionRequiredToRead": "secretRead", "allowedContributors": ["app:owned"] },
                { "id": "logicFile", "actionRequiredToRead": "secretRead", "appLogic": { "autoCreate": true } },
                { "id": "ref-data-as-pdf"{{(pdfAction is null ? "" : $", \"actionRequiredToRead\": \"{pdfAction}\"")}} }
              ]
            }
            """
        );

    private static AdditionalText UiFolder(
        string folder,
        string? defaultDataType,
        string[]? order = null,
        string[]? excludedPages = null,
        string[]? excludedComponents = null,
        string? pdfLayoutName = null,
        string? hideAppNameInPdf = null
    )
    {
        static string List(string[] items) => "[" + string.Join(", ", items.Select(i => $"\"{i}\"")) + "]";

        var pages = new List<string> { $"\"order\": {List(order ?? ["Page1"])}" };
        if (excludedPages is not null)
            pages.Add($"\"excludeFromPdf\": {List(excludedPages)}");
        if (pdfLayoutName is not null)
            pages.Add($"\"pdfLayoutName\": \"{pdfLayoutName}\"");
        if (hideAppNameInPdf is not null)
            pages.Add($"\"hideAppNameInPdf\": {hideAppNameInPdf}");

        var settings = new StringBuilder("{ ");
        if (defaultDataType is not null)
            settings.Append($"\"defaultDataType\": \"{defaultDataType}\", ");
        settings.Append($"\"pages\": {{ {string.Join(", ", pages)} }}");
        if (excludedComponents is not null)
            settings.Append($", \"components\": {{ \"excludeFromPdf\": {List(excludedComponents)} }}");
        settings.Append(" }");

        return new InMemoryAdditionalText(AppRoot + $"ui/{folder}/Settings.json", settings.ToString());
    }

    private static AdditionalText Layout(string folder, string page, params string[] components) =>
        PageLayout(folder, page, null, components);

    private static AdditionalText PageLayout(string folder, string page, string? hidden, params string[] components) =>
        new InMemoryAdditionalText(
            AppRoot + $"ui/{folder}/layouts/{page}.json",
            $$"""{ "data": { {{(hidden is null ? "" : $"\"hidden\": {hidden}, ")}}"layout": [{{string.Join(
                ", ",
                components
            )}}] } }"""
        );

    private static string Component(string id, string type, string? bindings = null, string? hidden = null)
    {
        var json = new StringBuilder($"{{ \"id\": \"{id}\", \"type\": \"{type}\"");
        if (bindings is not null)
            json.Append($", \"dataModelBindings\": {bindings}");
        if (hidden is not null)
            json.Append($", \"hidden\": {hidden}");
        return json.Append(" }").ToString();
    }

    private static string PdfTask(string id, params string[] autoPdfTaskIds)
    {
        var taskIds = string.Concat(autoPdfTaskIds.Select(t => $"<altinn:taskId>{t}</altinn:taskId>"));
        var autoPdf = autoPdfTaskIds.Length == 0 ? "" : $"<altinn:autoPdfTaskIds>{taskIds}</altinn:autoPdfTaskIds>";
        return ServiceTask(
            id,
            "pdf",
            $"<altinn:pdfConfig><altinn:filenameTextResourceKey>name</altinn:filenameTextResourceKey>{autoPdf}</altinn:pdfConfig>"
        );
    }

    private static string SubformPdfTask(string id, string uiFolder) =>
        ServiceTask(
            id,
            "subformPdf",
            $"<altinn:subformPdfConfig><altinn:filenameTextResourceKey>name</altinn:filenameTextResourceKey><altinn:subformUiFolder>{uiFolder}</altinn:subformUiFolder></altinn:subformPdfConfig>"
        );

    private static string ServiceTask(string id, string taskType, string config) =>
        $"""
                <bpmn:serviceTask id="{id}">
                  <bpmn:extensionElements>
                    <altinn:taskExtension>
                      <altinn:taskType>{taskType}</altinn:taskType>
                      {config}
                    </altinn:taskExtension>
                  </bpmn:extensionElements>
                </bpmn:serviceTask>

            """;

    private static string Process(params string[] serviceTasks) =>
        $"""
            <?xml version="1.0" encoding="UTF-8"?>
            <bpmn:definitions xmlns:bpmn="http://www.omg.org/spec/BPMN/20100524/MODEL" xmlns:altinn="http://altinn.no/process" id="Definitions_1">
              <bpmn:process id="Altinn_Process_Definition" isExecutable="true">
                <bpmn:startEvent id="StartEvent_1" />
                <bpmn:task id="Task_1">
                  <bpmn:extensionElements>
                    <altinn:taskExtension>
                      <altinn:taskType>data</altinn:taskType>
                    </altinn:taskExtension>
                  </bpmn:extensionElements>
                </bpmn:task>
            {string.Concat(serviceTasks)}    <bpmn:endEvent id="EndEvent_1" />
              </bpmn:process>
            </bpmn:definitions>
            """;
}
