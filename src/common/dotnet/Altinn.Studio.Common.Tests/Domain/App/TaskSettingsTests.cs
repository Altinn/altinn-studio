using System;
using System.Text;
using System.Text.Json;
using Altinn.Studio.Common.AppTesting;
using Altinn.Studio.Common.Domain.App;
using Xunit;

namespace Altinn.Studio.Common.Tests.Domain.App;

using Assert = Xunit.Assert;

public sealed class TaskSettingsTests
{
    private static TaskBindings ReadBindings(string type = "data")
    {
        var reader = new TaskBindingReader();
        TestAppSource.Read(TaskBindingApps.SingleTask(type), reader);
        return reader.Build();
    }

    private static TaskSettings BindSubform(string json) =>
        TaskSettings.EnsureDefaultDataType(ReadBindings(), null, "model", Encoding.UTF8.GetBytes(json), "subform");

    [Fact]
    public void DomainIssuePreventsAnEditEvenWhenTheDocumentCouldBeWritten()
    {
        var edit = TaskSettings.EnsureDefaultDataType(ReadBindings(), "Task_1", "Model", null);
        Assert.Equal(new TaskSettings.InvalidBinding(TaskBindingIssue.UndeclaredDataType), edit);
    }

    [Fact]
    public void OptionalBindingDoesNotCreateASettingsFile()
    {
        var edit = TaskSettings.EnsureDefaultDataType(ReadBindings("feedback"), "Task_1", null, null);
        Assert.IsType<TaskSettings.Unchanged>(edit);
    }

    [Fact]
    public void EditsComposeWithoutAFileSystemOrAnUpgrade()
    {
        var facts = ReadBindings();
        const string original = "// før {\r\n{\r\n  \"custom\": \"A B\", // comment\r\n}\r\n";
        byte[] bytes = [.. Encoding.UTF8.Preamble, .. Encoding.UTF8.GetBytes(original)];
        var first = Assert.IsType<TaskSettings.Changed>(TaskSettings.EnsureLayoutType(bytes, "subform"));
        var second = Assert.IsType<TaskSettings.Changed>(
            TaskSettings.EnsureDefaultDataType(facts, null, "model", first.Content)
        );
        var repeated = TaskSettings.EnsureDefaultDataType(facts, null, "model", second.Content, "subform");
        Assert.IsType<TaskSettings.Unchanged>(repeated);
        const string expected =
            "// før {\r\n{\r\n  \"defaultDataType\": \"model\",\r\n  \"type\": \"subform\",\r\n  \"custom\": \"A B\", // comment\r\n}\r\n";
        Assert.Equal("\uFEFF" + expected, Encoding.UTF8.GetString(second.Content.Span));
        Assert.Equal("\uFEFF" + original, Encoding.UTF8.GetString(bytes));
    }

    [Theory]
    [InlineData("""{"defaultDataType":"model"}""")]
    [InlineData("""{"DefaultDataType":"model"}""")]
    [InlineData("""{"default\u0044ataType":"mo\u0064el"}""")]
    public void MatchingDocumentNeedsNoRewrite(string json)
    {
        Assert.Equal("model", TaskSettingsDocument.Parse(json)?.DefaultDataType);
        var edit = TaskSettings.EnsureDefaultDataType(ReadBindings(), "Task_1", "model", Encoding.UTF8.GetBytes(json));
        Assert.IsType<TaskSettings.Unchanged>(edit);
    }

    [Fact]
    public void SubformCompletionRespectsTheOriginalDeclarationAndItsSpelling()
    {
        const string json = """{/* binding */"DefaultDataType":"Model","custom":{"Type":"other"},}""";
        var settings = Assert.IsType<TaskSettingsDocument>(TaskSettingsDocument.Parse(json));
        Assert.Equal("Model", settings.DefaultDataType);
        Assert.False(settings.HasLayoutType);

        var changed = Assert.IsType<TaskSettings.Changed>(settings.CompleteSubform("different"));
        Assert.Equal(json.Insert(1, "\n  \"type\": \"subform\","), Encoding.UTF8.GetString(changed.Content.Span));
        var updated = Assert.IsType<TaskSettingsDocument>(TaskSettingsDocument.Parse(changed.Content));
        Assert.Equal("subform", updated.LayoutType);
        Assert.IsType<TaskSettings.Unchanged>(updated.CompleteSubform("Model"));
    }

    [Theory]
    [InlineData("""{"DefaultDataType":null,"Type":null}""")]
    [InlineData("""{"DEFAULTDATATYPE":"  ","TYPE":42}""")]
    public void ADeclarationWithoutAUsableValueIsNeverOverwritten(string json)
    {
        var settings = Assert.IsType<TaskSettingsDocument>(TaskSettingsDocument.Parse(json));
        Assert.True(settings.HasDefaultDataType);
        Assert.True(settings.HasLayoutType);
        Assert.Null(settings.DefaultDataType);
        Assert.IsType<TaskSettings.Unchanged>(settings.CompleteSubform("model"));
    }

    [Fact]
    public void OnlyMissingRootPropertiesAreInserted()
    {
        const string json = """{"Type":"subform","custom":{"defaultDataType":"other","x":1.0e0}}""";
        var edit = BindSubform(json);
        var changed = Assert.IsType<TaskSettings.Changed>(edit);
        Assert.Equal(
            json.Insert(json.Length - 1, ",\n  \"defaultDataType\": \"model\""),
            Encoding.UTF8.GetString(changed.Content.Span)
        );
    }

    [Fact]
    public void AnAbsentDocumentCanBeCreatedButAnEmptyFileIsInvalid()
    {
        var facts = ReadBindings();
        var created = TaskSettings.EnsureDefaultDataType(facts, null, "model", null, "subform");
        var changed = Assert.IsType<TaskSettings.Changed>(created);
        Assert.Equal(
            "{\n  \"defaultDataType\": \"model\",\n  \"type\": \"subform\"\n}",
            Encoding.UTF8.GetString(changed.Content.Span)
        );
        var empty = TaskSettings.EnsureDefaultDataType(facts, "Task_1", "model", ReadOnlyMemory<byte>.Empty);
        Assert.Equal(new TaskSettings.Conflict(TaskSettingsIssue.InvalidSettings), empty);
    }

    [Fact]
    public void ACommentAloneDoesNotRequireASeparator()
    {
        byte[] bytes = [0xff, .. "{/* keep */}"u8, 0xff];
        var edit = TaskSettings.EnsureLayoutType(bytes.AsMemory(1, bytes.Length - 2), "subform");
        var changed = Assert.IsType<TaskSettings.Changed>(edit);
        Assert.Equal("{\n  \"type\": \"subform\"/* keep */}", Encoding.UTF8.GetString(changed.Content.Span));
    }

    [Fact]
    public void InsertedValuesAreEscapedAsJsonStrings()
    {
        const string type = "ø\"\\\n\t\u0001";
        var edit = TaskSettings.EnsureLayoutType(null, type);
        var changed = Assert.IsType<TaskSettings.Changed>(edit);
        using var document = JsonDocument.Parse(changed.Content);
        Assert.Equal(type, document.RootElement.GetProperty("type").GetString());
        Assert.IsType<TaskSettings.Unchanged>(TaskSettings.EnsureLayoutType(changed.Content, type));
    }

    [Theory]
    [InlineData("""{"defaultDataType":"other"}""")]
    [InlineData("""{"defaultDataType":"Model"}""")]
    [InlineData("""{"TYPE":"receipt"}""")]
    [InlineData("""{"type":null}""")]
    [InlineData("""{"type":[]}""")]
    public void AConflictCannotExposeAPartialEdit(string json)
    {
        var edit = BindSubform(json);
        Assert.Equal(new TaskSettings.Conflict(TaskSettingsIssue.ConflictingValue), edit);
    }

    [Theory]
    [InlineData("""{"defaultDataType":"model","defaultDataType":"model"}""")]
    [InlineData("""{"DefaultDataType":"model","defaultDataType":"model"}""")]
    [InlineData("""{"type":"subform","T\u0079pe":"subform"}""")]
    [InlineData("""{"custom":{"x":1,"x":2}}""")]
    [InlineData("""{"custom":1} {}""")]
    [InlineData("""{"custom":/*""")]
    [InlineData("null")]
    [InlineData("[]")]
    public void MalformedOrAmbiguousDocumentsCannotBeEdited(string json)
    {
        Assert.Null(TaskSettingsDocument.Parse(json));
        var edit = BindSubform(json);
        Assert.Equal(new TaskSettings.Conflict(TaskSettingsIssue.InvalidSettings), edit);
    }

    [Fact]
    public void AnUnpairedSurrogateCannotBeWrittenAsAReplacementCharacter()
    {
        var edit = TaskSettings.EnsureLayoutType(null, "\uD800");
        Assert.Equal(new TaskSettings.Conflict(TaskSettingsIssue.InvalidSettings), edit);
    }

    [Fact]
    public void InvalidUtf8IsNeverReplacedEvenInsideAComment()
    {
        byte[] bytes = [.. "{/*"u8, 0xff, .. "*/}"u8];
        var edit = TaskSettings.EnsureLayoutType(bytes, "subform");
        Assert.Equal(new TaskSettings.Conflict(TaskSettingsIssue.InvalidSettings), edit);
    }
}
