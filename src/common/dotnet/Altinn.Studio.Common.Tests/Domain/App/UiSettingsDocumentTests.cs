using System;
using Altinn.Studio.Common.Domain;
using Altinn.Studio.Common.Domain.App;
using Xunit;

namespace Altinn.Studio.Common.Tests.Domain.App;

using Assert = Xunit.Assert;

public sealed class UiSettingsDocumentTests
{
    private static FormsUiSettingsDocument Document(string text)
    {
        Assert.True(FormsUiSettingsDocument.TryParse(TextContent.From(text), out var document, out _));
        return document;
    }

    [Theory]
    [InlineData("""{"pages":{"order":["a"]}}""", null, null)]
    [InlineData("""{"defaultDataType":"model","type":"subform"}""", "model", "subform")]
    [InlineData("""{"DefaultDataType":"model","Type":null}""", "model", null)]
    [InlineData("""{"default\u0044ataType":"mo\u0064el"}""", "model", null)]
    public void V9ParsesWhatTheFolderIsForAndIgnoresCaseInTheNames(string text, string? dataType, string? type)
    {
        Assert.True(new V9UiSettingsParser(Document(text)).TryParse(out var settings, out _));
        Assert.Equal((dataType, type), (settings.DefaultDataType, settings.Type));
    }

    [Theory]
    [InlineData("""{"defaultDataType":1}""", "WrongType /defaultDataType")]
    [InlineData("""{"defaultDataType":"a","defaultDataType":"a"}""", "Repeated /defaultDataType")]
    [InlineData("""{"defaultDataType":"a","DefaultDataType":"a"}""", "Repeated /defaultDataType")]
    [InlineData("""{"type":[]}""", "WrongType /type")]
    public void SettingsThatCannotBeReadAreAProblem(string text, string expected)
    {
        Assert.False(new V9UiSettingsParser(Document(text)).TryParse(out _, out var problem));
        Assert.Equal(expected, $"{problem.Kind} {problem.Path}");
    }

    [Theory]
    [InlineData("")]
    [InlineData("""{"custom":1} {}""")]
    [InlineData("""{"custom":/*""")]
    [InlineData("null")]
    [InlineData("[]")]
    public void EmptyOrMalformedSettingsCannotBeParsed(string text)
    {
        Assert.False(FormsUiSettingsDocument.TryParse(TextContent.From(text), out _, out _));
    }

    [Fact]
    public void AWriterPreservesBomCrlfLeadingCommentsNestedPropertiesAndEscapesValues()
    {
        const string original =
            "// før {\r\n{\r\n  \"Type\": \"subform\",\r\n  \"custom\": { \"defaultDataType\": \"other\", \"x\": 1.0e0 }, // comment\r\n}\r\n";
        Assert.True(
            FormsUiSettingsDocument.TryParse(TextContent.From(original, hasBom: true), out var document, out _)
        );
        var edit = document.Edit();

        new V9UiSettingsWriter(edit).SetDefaultDataType("model");

        var content = edit.ToContent();
        Assert.True(content.HasBom);
        Assert.Equal(
            "// før {\r\n{\r\n  \"Type\": \"subform\",\r\n  \"custom\": { \"defaultDataType\": \"other\", \"x\": 1.0e0 },\r\n  \"defaultDataType\": \"model\", // comment\r\n}\r\n",
            content.Value
        );
        Assert.True(FormsUiSettingsDocument.TryParse(content, out var parsed, out _));
        Assert.True(new V9UiSettingsParser(parsed).TryParse(out var settings, out _));
        Assert.Equal(("model", "subform"), (settings.DefaultDataType, settings.Type));

        const string escaped = "ø\"\\\n\t\u0001";
        Assert.True(FormsUiSettingsDocument.TryParse(FormsUiSettingsDocument.Empty, out var empty, out _));
        var escapedEdit = empty.Edit();
        new V9UiSettingsWriter(escapedEdit).SetType(escaped);
        Assert.True(FormsUiSettingsDocument.TryParse(escapedEdit.ToContent(), out var escapedDoc, out _));
        Assert.True(new V9UiSettingsParser(escapedDoc).TryParse(out var escapedSettings, out _));
        Assert.Equal(escaped, escapedSettings.Type);
    }

    [Fact]
    public void AWriterSetsWhatTheFolderIsForAndLeavesTheRestAsWritten()
    {
        var document = Document(
            """
            {
              // the order of the pages
              "pages": { "order": ["a"] },
              "Type": "old"
            }
            """
        );
        var edit = document.Edit();
        var writer = new V9UiSettingsWriter(edit);

        writer.SetDefaultDataType("model");
        writer.SetType("subform");

        Assert.True(FormsUiSettingsDocument.TryParse(edit.ToContent(), out var changed, out _));
        Assert.True(new V9UiSettingsParser(changed).TryParse(out var settings, out _));
        Assert.Equal(("model", "subform"), (settings.DefaultDataType, settings.Type));
        Assert.Contains("// the order of the pages", edit.ToContent().Value, StringComparison.Ordinal);
    }

    [Fact]
    public void AWriterSetsWhatAnEmptyFileIsFor()
    {
        Assert.True(FormsUiSettingsDocument.TryParse(FormsUiSettingsDocument.Empty, out var document, out _));
        var edit = document.Edit();

        new V9UiSettingsWriter(edit).SetDefaultDataType("model");

        Assert.True(FormsUiSettingsDocument.TryParse(edit.ToContent(), out var changed, out _));
        Assert.True(new V9UiSettingsParser(changed).TryParse(out var settings, out _));
        Assert.Equal("model", settings.DefaultDataType);
    }

    [Fact]
    public void V9ParsesPagesOrderGroupsAndPdfLayoutName()
    {
        var document = Document(
            """
            {
              "pages": {
                "order": ["Page1", "Page2"],
                "groups": [{ "order": ["GroupA"] }, { "order": ["GroupB", "GroupC"] }],
                "pdfLayoutName": "PdfLayout"
              }
            }
            """
        );

        Assert.True(new V9UiSettingsParser(document).TryParsePages(out var pages, out _));
        Assert.NotNull(pages);
        Assert.True(pages.HasOrder);
        Assert.Equal(["Page1", "Page2"], pages.Order);
        Assert.Equal(2, pages.Groups?.Count);
        Assert.Equal(["GroupA"], pages.Groups?[0]);
        Assert.Equal(["GroupB", "GroupC"], pages.Groups?[1]);
        Assert.Equal("PdfLayout", pages.PdfLayoutName);
    }

    [Theory]
    [InlineData("""{"pages":1}""", "WrongType /pages")]
    [InlineData("""{"pages":{"order":"a"}}""", "WrongType /pages/order")]
    [InlineData("""{"pages":{"order":[1]}}""", "WrongType /pages/order/0")]
    [InlineData("""{"pages":{"order":["a"],"order":["b"]}}""", "Repeated /pages/order")]
    [InlineData("""{"pages":{"groups":{}}}""", "WrongType /pages/groups")]
    [InlineData("""{"pages":{"pdfLayoutName":1}}""", "WrongType /pages/pdfLayoutName")]
    public void InvalidPagesSectionIsAProblem(string text, string expected)
    {
        Assert.False(new V9UiSettingsParser(Document(text)).TryParsePages(out _, out var problem));
        Assert.Equal(expected, $"{problem.Kind} {problem.Path}");
    }

    [Fact]
    public void AWriterReplacesPageOrderAndKeepsFormattingAndComments()
    {
        var document = Document(
            """
            {
              // Written by Altinn Studio
              "pages": { "order": [ "ServiceTask" ], "pdfLayoutName": "PdfLayout" },
              "defaultDataType": "Model"
            }
            """
        );
        var edit = document.Edit();

        new V9UiSettingsWriter(edit).SetPageOrder([]);

        Assert.Equal(
            """
            {
              // Written by Altinn Studio
              "pages": { "order": [], "pdfLayoutName": "PdfLayout" },
              "defaultDataType": "Model"
            }
            """,
            edit.ToContent().Value
        );
    }

    [Fact]
    public void V9ParsesSchemaAndHideAppNameInPdfAndWritesPdfSettingsAndRemovals()
    {
        var document = Document(
            """
            {
              "$schema": "https://altinncdn.no/toolkits/altinn-app-frontend/4/schemas/json/layout/layoutSettings.schema.v1.json",
              "pages": {
                "order": ["Page1"],
                "groups": [{ "order": ["Page1"] }],
                "pdfLayoutName": "PdfLayout",
                "hideAppNameInPdf": true
              }
            }
            """
        );
        var parser = new V9UiSettingsParser(document);
        Assert.True(parser.TryParse(out var settings, out _));
        Assert.Equal(
            "https://altinncdn.no/toolkits/altinn-app-frontend/4/schemas/json/layout/layoutSettings.schema.v1.json",
            settings.Schema
        );
        Assert.True(parser.TryParsePages(out var pages, out _));
        Assert.Equal(new FormsExpression.Bool(true), pages?.HideAppNameInPdf);

        var edit = document.Edit();
        var writer = new V9UiSettingsWriter(edit);
        Assert.True(writer.RemovePageGroups());
        Assert.True(writer.RemovePdfLayoutName());
        writer.SetPageOrder([]);

        var afterRemoval = Document(edit.ToContent().Value);
        var afterParser = new V9UiSettingsParser(afterRemoval);
        Assert.True(afterParser.TryParsePages(out var afterPages, out _));
        Assert.NotNull(afterPages);
        Assert.Empty(afterPages.Order);
        Assert.Null(afterPages.Groups);
        Assert.Null(afterPages.PdfLayoutName);

        Assert.True(FormsUiSettingsDocument.TryParse(FormsUiSettingsDocument.Empty, out var empty, out _));
        var pdfEdit = empty.Edit();
        var pdfWriter = new V9UiSettingsWriter(pdfEdit);
        pdfWriter.SetSchema("https://altinncdn.no/schemas/json/layout/layoutSettings.schema.v1.json");
        pdfWriter.SetDefaultDataType("model");
        pdfWriter.SetPdfPages("PdfLayout", [], new FormsExpression.Bool(true));

        var pdfDoc = Document(pdfEdit.ToContent().Value);
        var pdfParser = new V9UiSettingsParser(pdfDoc);
        Assert.True(pdfParser.TryParse(out var pdfSettings, out _));
        Assert.Equal("https://altinncdn.no/schemas/json/layout/layoutSettings.schema.v1.json", pdfSettings.Schema);
        Assert.Equal("model", pdfSettings.DefaultDataType);
        Assert.True(pdfParser.TryParsePages(out var pdfPages, out _));
        Assert.NotNull(pdfPages);
        Assert.Equal("PdfLayout", pdfPages.PdfLayoutName);
        Assert.Equal(new FormsExpression.Bool(true), pdfPages.HideAppNameInPdf);
        Assert.True(pdfPages.HasOrder);
        Assert.Empty(pdfPages.Order);
    }

    [Fact]
    public void V9ParsesAndWritesPagesAndGlobalShownValidations()
    {
        var taskDoc = Document(
            """
            {
              // Validation
              "pages": {
                "validationOnNavigation": { "page": "current", "show": ["Schema", "Required"] }
              }
            }
            """
        );
        Assert.True(new V9UiSettingsParser(taskDoc).TryParsePagesShownValidations(out var pagesShown, out _));
        Assert.NotNull(pagesShown);
        Assert.Equal("/pages/validationOnNavigation/show", pagesShown.Path);
        Assert.Equal("current", pagesShown.Page);
        Assert.Equal(["Schema", "Required"], pagesShown.Types);

        var taskEdit = taskDoc.Edit();
        new V9UiSettingsWriter(taskEdit).SetShownValidations(pagesShown, ["Schema", "Invalid", "Required"]);
        Assert.Equal(
            """
            {
              // Validation
              "pages": {
                "validationOnNavigation": { "page": "current", "show": ["Schema", "Invalid", "Required"] }
              }
            }
            """,
            taskEdit.ToContent().Value
        );

        var globalDoc = Document("""{"validationOnNavigation":{"show":["Schema"]}}""");
        Assert.True(new V9UiSettingsParser(globalDoc).TryParseGlobalShownValidations(out var globalShown, out _));
        Assert.NotNull(globalShown);
        Assert.Equal("/validationOnNavigation/show", globalShown.Path);
        Assert.Null(globalShown.Page);
        Assert.Equal(["Schema"], globalShown.Types);

        var globalEdit = globalDoc.Edit();
        new V9UiSettingsWriter(globalEdit).SetShownValidations(globalShown, ["Schema", "Invalid"]);
        Assert.Equal("""{"validationOnNavigation":{"show":["Schema", "Invalid"]}}""", globalEdit.ToContent().Value);

        Assert.Throws<ArgumentException>(() =>
            new V9UiSettingsWriter(taskDoc.Edit()).SetShownValidations(globalShown, ["Schema"])
        );
    }

    [Theory]
    [InlineData("""{"pages":1}""", "WrongType /pages")]
    [InlineData("""{"pages":{},"pages":{}}""", "Repeated /pages")]
    [InlineData("""{"pages":{"validationOnNavigation":[]}}""", "WrongType /pages/validationOnNavigation")]
    [InlineData(
        """{"pages":{"validationOnNavigation":{"show":"Schema"}}}""",
        "WrongType /pages/validationOnNavigation/show"
    )]
    [InlineData(
        """{"pages":{"validationOnNavigation":{"show":[1]}}}""",
        "WrongType /pages/validationOnNavigation/show/0"
    )]
    public void InvalidPagesShownValidationsAreAProblem(string text, string expected)
    {
        Assert.False(new V9UiSettingsParser(Document(text)).TryParsePagesShownValidations(out _, out var problem));
        Assert.Equal(expected, $"{problem.Kind} {problem.Path}");
    }

    [Theory]
    [InlineData("""{"validationOnNavigation":1}""", "WrongType /validationOnNavigation")]
    [InlineData(
        """{"validationOnNavigation":{"page":1,"show":["Schema"]}}""",
        "WrongType /validationOnNavigation/page"
    )]
    [InlineData("""{"validationOnNavigation":{"show":[true]}}""", "WrongType /validationOnNavigation/show/0")]
    public void InvalidGlobalShownValidationsAreAProblem(string text, string expected)
    {
        Assert.False(new V9UiSettingsParser(Document(text)).TryParseGlobalShownValidations(out _, out var problem));
        Assert.Equal(expected, $"{problem.Kind} {problem.Path}");
    }
}
