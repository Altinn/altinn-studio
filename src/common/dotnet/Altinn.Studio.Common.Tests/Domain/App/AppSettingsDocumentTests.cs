using System;
using Altinn.Studio.Common.Domain;
using Altinn.Studio.Common.Domain.App;
using Xunit;

namespace Altinn.Studio.Common.Tests.Domain.App;

using Assert = Xunit.Assert;

public sealed class AppSettingsDocumentTests
{
    private static readonly AppSetting<bool> _flag = AppSetting.Flag("Section:Inner:Flag");
    private static readonly AppSetting<string> _text = AppSetting.Text("Section:Text");

    private static AppSettingsDocument Document(string text)
    {
        Assert.True(AppSettingsDocument.TryParse(TextContent.From(text), out var document, out _));
        return document;
    }

    [Theory]
    [InlineData("""{"Section":{"Inner":{"Flag":true}}}""", true)]
    [InlineData("""{"section":{"INNER":{"flag":"False"}}}""", false)]
    [InlineData("""{"Section:Inner":{"Flag":" true "}}""", true)]
    [InlineData("""{"Section:Inner:Flag":false}""", false)]
    public void ASettingIsReadByItsKeyHoweverTheKeyIsWritten(string text, bool expected)
    {
        var document = Document(text);

        Assert.Empty(document.Problems);
        Assert.True(new AppSettingsParser(document).TryParse(_flag, out var value, out _));
        Assert.Equal(expected, value?.Value);
    }

    [Theory]
    [InlineData("""{"Section":{"Text":"a b"}}""", "a b")]
    [InlineData("""{"Section":{"Text":12.50}}""", "12.50")]
    [InlineData("""{"Section":{"Text":true}}""", "true")]
    public void AValueIsATextThatIsReadAsTheTypeOfTheSetting(string text, string expected)
    {
        Assert.True(new AppSettingsParser(Document(text)).TryParse(_text, out var value, out _));
        Assert.Equal(expected, value?.Value);
    }

    [Theory]
    [InlineData("""{}""")]
    [InlineData("""{"Section":{"Inner":{"Flag":null}}}""")]
    [InlineData("""{"Section":{"Inner":{"Flag":{"On":true}}}}""")]
    [InlineData("""{"Section":{"Inner":{"Flag":[true]}}}""")]
    [InlineData("""{"Section":{"Inner":[{"Flag":true}]}}""")]
    public void ASettingTheFileGivesNoValueHasNone(string text)
    {
        Assert.True(new AppSettingsParser(Document(text)).TryParse(_flag, out var value, out _));
        Assert.Null(value);
    }

    [Fact]
    public void AValueThatIsNotOfTheTypeIsAProblemAndSaysWhere()
    {
        var document = Document("{\n  \"Section\": { \"Inner\": { \"Flag\": \"maybe\" }, \"Text\": \"x\" }\n}");
        var parser = new AppSettingsParser(document);

        Assert.False(parser.TryParse(_flag, out var value, out var problem));
        Assert.Null(value);
        Assert.Equal(
            (nameof(AppFileProblemKind.WrongType), "Section:Inner:Flag", 2),
            (problem.Kind.ToString(), problem.Path, problem.Range.Start.Line)
        );
        Assert.True(parser.TryParse(_text, out var text, out _));
        Assert.Equal(("x", 2), (text?.Value, text?.Range.Start.Line));
    }

    [Theory]
    [InlineData("""{"Section":{"Text":"a"},"section":{"text":"b"}}""")]
    [InlineData("""{"Section":{"Text":"a"},"Section:Text":"b"}""")]
    public void AKeyGivenTwoValuesIsAProblemOfTheDocument(string text)
    {
        var problem = Assert.Single(Document(text).Problems);

        Assert.Equal(nameof(AppFileProblemKind.Repeated), problem.Kind.ToString());
        Assert.Equal("Section:Text", problem.Path, ignoreCase: true);
    }

    [Theory]
    [InlineData(
        "{\n  \"Section\": {\n    \"Text\": \"a\", // why\n    \"Other\": 1\n  }\n}",
        "{\n  \"Section\": {\n    // why\n    \"Other\": 1\n  }\n}"
    )]
    [InlineData(
        "{\n  \"Section\": {\n    \"Other\": 1,\n    \"Text\": \"a\"\n  }\n}",
        "{\n  \"Section\": {\n    \"Other\": 1\n  }\n}"
    )]
    [InlineData("""{"Section":{"Text":null}}""", """{"Section":{}}""")]
    [InlineData("""{"Section:Text":"a","Other":1}""", """{"Other":1}""")]
    public void ASettingIsRemovedWithNothingElseTouched(string text, string expected)
    {
        var document = Document(text);
        var edit = document.Edit();

        Assert.True(new AppSettingsWriter(document, edit).Remove(_text));

        Assert.Equal(expected, edit.ToContent().Value);
    }

    [Fact]
    public void RemovingASettingTheFileDoesNotGiveChangesNothing()
    {
        var document = Document("""{"Section":{"Text":{"Nested":1}}}""");
        var edit = document.Edit();

        Assert.False(new AppSettingsWriter(document, edit).Remove(_text));
        Assert.False(new AppSettingsWriter(document, edit).Remove(_flag));

        Assert.Same(document.Content, edit.ToContent());
        Assert.Throws<ArgumentException>(() => new AppSettingsWriter(Document("{}"), edit));
    }

    [Theory]
    [InlineData("""{"Fiks":{"SuccessHandling":{"MarkInstanceComplete":true}}}""", "Fiks", true)]
    [InlineData("""{"app-fiks":{"successHandling":{"markInstanceComplete":"false"}}}""", "App-Fiks", false)]
    [InlineData("""{"Outer":{"Fiks":{"SuccessHandling":{"MarkInstanceComplete":true}}}}""", "Outer:Fiks", true)]
    public void ASettingOfASectionIsReadInTheSectionTheCodeNames(string text, string section, bool expected)
    {
        var setting = SectionSetting.Flag("SuccessHandling:MarkInstanceComplete").In(section);

        Assert.Equal(section + ":SuccessHandling:MarkInstanceComplete", setting.Key);
        Assert.True(new AppSettingsParser(Document(text)).TryParse(setting, out var value, out _));
        Assert.Equal(expected, value?.Value);
    }

    [Fact]
    public void ASettingOfASectionIsNotReadInAnotherSection()
    {
        var setting = SectionSetting.Flag("SuccessHandling:MarkInstanceComplete");
        var document = Document("""{"Other":{"SuccessHandling":{"MarkInstanceComplete":true}}}""");
        var edit = document.Edit();

        Assert.True(new AppSettingsParser(document).TryParse(setting.In("Fiks"), out var value, out _));
        Assert.Null(value);
        Assert.False(new AppSettingsWriter(document, edit).Remove(setting.In("Fiks")));
        Assert.True(new AppSettingsWriter(document, edit).Remove(setting.In("Other")));
        Assert.Equal("""{"Other":{"SuccessHandling":{}}}""", edit.ToContent().Value);
    }
}
