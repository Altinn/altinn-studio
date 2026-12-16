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

    [Theory]
    [InlineData("""{"AppSettings":{"RemoveHiddenData":true}}""", true)]
    [InlineData("""{"appSettings":{"removeHiddenData":null}}""", true)]
    [InlineData("""{"AppSettings:RemoveHiddenData":false}""", true)]
    [InlineData("""{"AppSettings":{"Other":true}}""", false)]
    public void IsConfiguredDetectsNestedAndFlattenedSettingsRegardlessOfCaseOrValue(string text, bool configured)
    {
        Assert.Equal(configured, new AppSettingsParser(Document(text)).IsConfigured(V9Settings.RemoveHiddenData));
    }

    [Fact]
    public void TrySetAddsFlagToExistingOrMissingSectionAndPreservesFormatting()
    {
        var existing = Document(
            "{\r\n\t// Local overrides\r\n\t\"appSettings\": { // case-insensitive\r\n\t\t\"AppOidcProvider\": \"altinn\",\r\n\t},\r\n}\r\n"
        );
        var existingEdit = existing.Edit();
        Assert.True(new AppSettingsWriter(existing, existingEdit).TrySet(V9Settings.RemoveHiddenData, false));
        var updated = Document(existingEdit.ToContent().Value);
        Assert.True(new AppSettingsParser(updated).TryParse(V9Settings.RemoveHiddenData, out var parsed, out _));
        Assert.False(parsed?.Value);
        Assert.Contains("// Local overrides", existingEdit.ToContent().Value, StringComparison.Ordinal);
        Assert.Contains("\r\n", existingEdit.ToContent().Value, StringComparison.Ordinal);

        var missingSection = Document("{\n  \"Logging\": {}\n}\n");
        var missingEdit = missingSection.Edit();
        Assert.True(new AppSettingsWriter(missingSection, missingEdit).TrySet(V9Settings.RemoveHiddenData, false));
        var created = Document(missingEdit.ToContent().Value);
        Assert.True(new AppSettingsParser(created).TryParse(V9Settings.RemoveHiddenData, out var createdVal, out _));
        Assert.False(createdVal?.Value);

        var emptySection = Document("{\n  \"AppSettings\": {\n  }\n}\n");
        var emptyEdit = emptySection.Edit();
        Assert.True(new AppSettingsWriter(emptySection, emptyEdit).TrySet(V9Settings.RemoveHiddenData, false));
        Assert.True(
            new AppSettingsParser(Document(emptyEdit.ToContent().Value)).TryParse(
                V9Settings.RemoveHiddenData,
                out var emptyVal,
                out _
            )
        );
        Assert.False(emptyVal?.Value);
    }

    [Fact]
    public void TrySetReturnsFalseWhenSectionIsNotAnObject()
    {
        var document = Document("""{ "AppSettings": "not an object" }""");
        var edit = document.Edit();

        Assert.False(new AppSettingsWriter(document, edit).TrySet(V9Settings.RemoveHiddenData, false));
        Assert.Same(document.Content, edit.ToContent());
    }
}
