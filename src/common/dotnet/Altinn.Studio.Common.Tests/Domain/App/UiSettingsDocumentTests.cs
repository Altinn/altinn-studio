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
    public void V9ParsesWhatTheFolderIsForAndIgnoresCaseInTheNames(string text, string? dataType, string? type)
    {
        Assert.True(new V9UiSettingsParser(Document(text)).TryParse(out var settings, out _));
        Assert.Equal((dataType, type), (settings.DefaultDataType, settings.Type));
    }

    [Theory]
    [InlineData("""{"defaultDataType":1}""", "WrongType /defaultDataType")]
    [InlineData("""{"defaultDataType":"a","DefaultDataType":"a"}""", "Repeated /defaultDataType")]
    [InlineData("""{"type":[]}""", "WrongType /type")]
    public void SettingsThatCannotBeReadAreAProblem(string text, string expected)
    {
        Assert.False(new V9UiSettingsParser(Document(text)).TryParse(out _, out var problem));
        Assert.Equal(expected, $"{problem.Kind} {problem.Path}");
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
}
