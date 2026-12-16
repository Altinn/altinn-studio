using Altinn.Studio.Common.Domain;
using Altinn.Studio.Common.Domain.App;
using Xunit;

namespace Altinn.Studio.Common.Tests.Domain.App;

using Assert = Xunit.Assert;

public sealed class FrontendDocumentsTests
{
    [Fact]
    public void IndexKeepsBomIndentationAndMixedLineBreaks()
    {
        var input = TextContent.From(
            "<!-- Fonts -->\r\n  <script src='altinn-app-frontend.js'></script>\n\r\n",
            hasBom: true
        );
        Assert.True(FormsIndexDocument.TryParse(input.Encode(), out var page, out _));
        var edit = page.Edit();
        var writer = new V8IndexWriter(edit);
        foreach (var asset in Frontend3IndexParser.Assets(page))
            Assert.True(writer.SetFrontend4Asset(asset));
        Assert.True(edit.ToContent().HasBom);
        Assert.Equal(
            "  <script src=\"https://altinncdn.no/toolkits/altinn-app-frontend/4/altinn-app-frontend.js\"></script>\n\r\n",
            edit.ToContent().Value
        );
    }

    [Fact]
    public void BindingUsesClassRefPresenceAndEscapesTheNamesInTheMapping()
    {
        var input = TextContent.From("""{"dataTypes":[{"id":"a\"b","taskId":"t\\x","appLogic":{"classRef":null}}]}""");
        Assert.True(FormsApplicationMetadataDocument.TryParse(input, out var app, out _));
        var binding = Frontend3ApplicationMetadataParser.FormBinding(app, out var problems);
        Assert.Empty(problems);
        Assert.NotNull(binding);
        Assert.True(FormsLayoutSetsDocument.TryParse(FormsLayoutSetsDocument.Empty, out var sets, out _));
        var edit = sets.Edit();
        V8LayoutSetsWriter.AddSet(edit, "form", binding.Value.DataType, binding.Value.Task);
        var read = V8LayoutSets.Parse(edit.ToContent(), out _);
        Assert.NotNull(read);
        Assert.Equal("a\"b", Assert.Single(read.Sets).DataType);
        Assert.Equal("t\\x", Assert.Single(read.Sets[0].Tasks));
    }

    [Fact]
    public void ReceiptNameIsCaseSensitiveAndIndependentOfPageOrder()
    {
        var input = TextContent.From("""{"ReceiptLayoutName":1,"receiptLayoutName":"done","pages":{"order":["a"]}}""");
        Assert.True(FormsUiSettingsDocument.TryParse(input, out var settings, out _));
        Assert.True(Frontend3UiSettingsParser.TryParseReceipt(settings, out var name, out _));
        Assert.Equal("done", name);
        var edit = settings.Edit();
        Frontend3UiSettingsWriter.RemoveReceiptLayoutName(edit);
        Assert.Equal("""{"ReceiptLayoutName":1,"pages":{"order":["a"]}}""", edit.ToContent().Value);
    }

    [Fact]
    public void FooterLinkTargetCanBeChangedWithoutRewritingOtherFields()
    {
        Assert.True(FormsFooterDocument.TryParse(V8FooterWriter.Default.Encode(), out var footer, out _));
        Assert.True(V8FooterParser.TryParseLinks(footer, out var links, out _));
        var link = Assert.Single(links);
        Assert.Equal("general.accessibility_url", link.Target);
        var edit = footer.Edit();
        V8FooterWriter.SetTarget(edit, link, "other");
        Assert.Equal(
            V8FooterWriter.Default.Value.Replace("general.accessibility_url", "other", System.StringComparison.Ordinal),
            edit.ToContent().Value
        );
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("""{"a":1,"$schema":"old"}""")]
    [InlineData("""{"$schema":false,"a":1}""")]
    [InlineData("""{"a":1,"$schema":"new","b":true}""")]
    public void WritesSchemaFirstAndOnlyOnce(string input)
    {
        Assert.True(JsonSchemaDocument.TryParse(TextContent.From(input), out var doc, out _));
        var edit = doc.Edit();
        Assert.True(new JsonSchemaWriter(edit).SetSchemaFirst("new"));
        var text = edit.ToContent();
        Assert.StartsWith("{\"$schema\"", text.Value);
        Assert.True(JsonSchemaDocument.TryParse(text, out var result, out _));
        Assert.Equal("new", result.Schema);
        Assert.False(new JsonSchemaWriter(result.Edit()).SetSchemaFirst("new"));
    }

    [Fact]
    public void VariableSourcesDoNotRequireAResourceId()
    {
        var input = TextContent.From(
            """{"resources":[{"variables":[{},null,{"dataSource":"model"},{"DataSource":"ignore"}]}]}"""
        );
        Assert.True(FormsTextResourcesDocument.TryParse(input, out var doc, out _));
        Assert.True(new FormsTextResourcesParser(doc).TryParseDataSources(out var sources, out _));
        Assert.Equal(["model"], sources);
    }

    [Fact]
    public void DescriptionChecksDeclaredSetsAgainstUiSettingsInEitherReadOrder()
    {
        var reader = new AppDescriptionReader();
        reader.Read(AppPath.Parse(AppPaths.Index), """<meta data-altinn-app-frontend-version="4">""");
        reader.Read(AppPath.Parse(AppPaths.TaskSettings("a")), "{}");
        reader.Read(AppPath.Parse(AppPaths.LayoutSets), """{"sets":[{"id":"a"},{"id":"b"},{"id":"c"}]}""");
        reader.Read(AppPath.Parse(AppPaths.TaskSettings("b")), "{}");
        Assert.Equal(["c"], Assert.IsAssignableFrom<AppDescription.FormsApp>(reader.Build()).LayoutSetsWithoutSettings);
    }

    [Fact]
    public void DuplicateRootSchemasAreAmbiguous()
    {
        var text = TextContent.From("""{"$schema":"first","$schema":"last"}""");
        Assert.True(JsonSchemaDocument.TryParse(text, out var doc, out _));
        Assert.Equal(AppFileProblemKind.Repeated, Assert.Single(doc.Problems).Kind);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("""{"DataTypes":[{"id":"a","taskId":"t","appLogic":{"classRef":"x"}}]}""")]
    public void Frontend3RequiresTheExactDataTypesName(string text)
    {
        Assert.True(FormsApplicationMetadataDocument.TryParse(TextContent.From(text), out var doc, out _));
        Assert.Null(Frontend3ApplicationMetadataParser.FormBinding(doc, out var problems));
        Assert.Equal("/dataTypes", Assert.Single(problems).Path);
    }
}
