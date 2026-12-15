using System.Text;
using System.Text.Json;
using Altinn.Studio.Cli.Upgrade.v8Tov9;
using Altinn.Studio.Common.AppTesting;
using Altinn.Studio.Common.Domain.App;

namespace Studioctl.Tests.Upgrade.v8Tov9;

public sealed class V9TaskSettingsTests
{
    private static V9UiBindings ReadBindings(string type = "data")
    {
        var app = TaskBindingApps.SingleTask(type);
        return V9UiBindings.From(
            TestAppSource.Path(AppPaths.Metadata),
            FormsApplicationMetadata.Parse(app.ReadText(AppPaths.Metadata)),
            TestAppSource.Path(AppPaths.Process),
            FormsProcess.TryParse(app.ReadText(AppPaths.Process))
        );
    }

    private static V9TaskSettingsEdit BindSubform(string json) =>
        V9TaskSettingsEdit.EnsureDefaultDataType(
            ReadBindings(),
            null,
            "model",
            Encoding.UTF8.GetBytes(json),
            "subform"
        );

    [Fact]
    public void DomainIssuePreventsAnEditEvenWhenTheDocumentCouldBeWritten()
    {
        var edit = V9TaskSettingsEdit.EnsureDefaultDataType(ReadBindings(), "Task_1", "Model", null);
        Assert.Equal(new V9TaskSettingsEdit.InvalidBinding(V9UiBindingIssue.UndeclaredDataType), edit);
    }

    [Fact]
    public void OptionalBindingDoesNotCreateASettingsFile()
    {
        var edit = V9TaskSettingsEdit.EnsureDefaultDataType(ReadBindings("feedback"), "Task_1", null, null);
        Assert.IsType<V9TaskSettingsEdit.Unchanged>(edit);
    }

    [Fact]
    public void EditsComposeWithoutAFileSystemOrAnUpgrade()
    {
        var facts = ReadBindings();
        const string original = "// før {\r\n{\r\n  \"custom\": \"A B\", // comment\r\n}\r\n";
        byte[] bytes = [.. Encoding.UTF8.Preamble, .. Encoding.UTF8.GetBytes(original)];
        var first = Assert.IsType<V9TaskSettingsEdit.Changed>(V9TaskSettingsEdit.EnsureLayoutType(bytes, "subform"));
        var second = Assert.IsType<V9TaskSettingsEdit.Changed>(
            V9TaskSettingsEdit.EnsureDefaultDataType(facts, null, "model", first.Content)
        );
        var repeated = V9TaskSettingsEdit.EnsureDefaultDataType(facts, null, "model", second.Content, "subform");
        Assert.IsType<V9TaskSettingsEdit.Unchanged>(repeated);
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
        Assert.Equal("model", V9TaskSettingsDocument.Parse(json)?.DefaultDataType);
        var edit = V9TaskSettingsEdit.EnsureDefaultDataType(
            ReadBindings(),
            "Task_1",
            "model",
            Encoding.UTF8.GetBytes(json)
        );
        Assert.IsType<V9TaskSettingsEdit.Unchanged>(edit);
    }

    [Fact]
    public void SubformCompletionRespectsTheOriginalDeclarationAndItsSpelling()
    {
        const string json = """{/* binding */"DefaultDataType":"Model","custom":{"Type":"other"},}""";
        var settings = Assert.IsType<V9TaskSettingsDocument>(V9TaskSettingsDocument.Parse(json));
        Assert.Equal("Model", settings.DefaultDataType);
        Assert.False(settings.HasLayoutType);

        var changed = Assert.IsType<V9TaskSettingsEdit.Changed>(settings.CompleteSubform("different"));
        Assert.Equal(json.Insert(1, "\n  \"type\": \"subform\","), Encoding.UTF8.GetString(changed.Content.Span));
        var updated = Assert.IsType<V9TaskSettingsDocument>(V9TaskSettingsDocument.Parse(changed.Content));
        Assert.Equal("subform", updated.LayoutType);
        Assert.IsType<V9TaskSettingsEdit.Unchanged>(updated.CompleteSubform("Model"));
    }

    [Theory]
    [InlineData("""{"DefaultDataType":null,"Type":null}""")]
    [InlineData("""{"DEFAULTDATATYPE":"  ","TYPE":42}""")]
    public void ADeclarationWithoutAUsableValueIsNeverOverwritten(string json)
    {
        var settings = Assert.IsType<V9TaskSettingsDocument>(V9TaskSettingsDocument.Parse(json));
        Assert.True(settings.HasDefaultDataType);
        Assert.True(settings.HasLayoutType);
        Assert.Null(settings.DefaultDataType);
        Assert.IsType<V9TaskSettingsEdit.Unchanged>(settings.CompleteSubform("model"));
    }

    [Fact]
    public void OnlyMissingRootPropertiesAreInserted()
    {
        const string json = """{"Type":"subform","custom":{"defaultDataType":"other","x":1.0e0}}""";
        var edit = BindSubform(json);
        var changed = Assert.IsType<V9TaskSettingsEdit.Changed>(edit);
        Assert.Equal(
            json.Insert(json.Length - 1, ",\n  \"defaultDataType\": \"model\""),
            Encoding.UTF8.GetString(changed.Content.Span)
        );
    }

    [Fact]
    public void AnAbsentDocumentCanBeCreatedButAnEmptyFileIsInvalid()
    {
        var facts = ReadBindings();
        var created = V9TaskSettingsEdit.EnsureDefaultDataType(facts, null, "model", null, "subform");
        var changed = Assert.IsType<V9TaskSettingsEdit.Changed>(created);
        Assert.Equal(
            "{\n  \"defaultDataType\": \"model\",\n  \"type\": \"subform\"\n}",
            Encoding.UTF8.GetString(changed.Content.Span)
        );
        var empty = V9TaskSettingsEdit.EnsureDefaultDataType(facts, "Task_1", "model", ReadOnlyMemory<byte>.Empty);
        Assert.Equal(new V9TaskSettingsEdit.Conflict(V9TaskSettingsIssue.InvalidSettings), empty);
    }

    [Fact]
    public void InsertedValuesAreEscapedAsJsonStrings()
    {
        const string type = "ø\"\\\n\t\u0001";
        var edit = V9TaskSettingsEdit.EnsureLayoutType(null, type);
        var changed = Assert.IsType<V9TaskSettingsEdit.Changed>(edit);
        using var document = JsonDocument.Parse(changed.Content);
        Assert.Equal(type, document.RootElement.GetProperty("type").GetString());
        Assert.IsType<V9TaskSettingsEdit.Unchanged>(V9TaskSettingsEdit.EnsureLayoutType(changed.Content, type));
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
        Assert.Equal(new V9TaskSettingsEdit.Conflict(V9TaskSettingsIssue.ConflictingValue), edit);
    }

    [Theory]
    [InlineData("""{"defaultDataType":"model","defaultDataType":"model"}""")]
    [InlineData("""{"DefaultDataType":"model","defaultDataType":"model"}""")]
    [InlineData("""{"custom":1} {}""")]
    [InlineData("""{"custom":/*""")]
    [InlineData("null")]
    [InlineData("[]")]
    public void MalformedOrAmbiguousDocumentsCannotBeEdited(string json)
    {
        Assert.Null(V9TaskSettingsDocument.Parse(json));
        var edit = BindSubform(json);
        Assert.Equal(new V9TaskSettingsEdit.Conflict(V9TaskSettingsIssue.InvalidSettings), edit);
    }
}
