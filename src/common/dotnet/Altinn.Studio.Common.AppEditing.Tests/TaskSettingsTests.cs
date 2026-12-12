using System;
using System.Text;
using Altinn.Studio.Common.Domain.App;
using Xunit;

namespace Altinn.Studio.Common.AppEditing.Tests;

using Assert = Xunit.Assert;

public sealed class TaskSettingsTests : AppSource
{
    private const string Metadata = """{"DataTypes":[{"ID":"model"}]}""";
    private const string Binding = """{"defaultDataType":"model"}""";

    private static string Process(string type) =>
        $"""
            <definitions xmlns="http://www.omg.org/spec/BPMN/20100524/MODEL" xmlns:a="http://altinn.no/process">
              <process>
                <task id="Task_1">
                  <extensionElements>
                    <a:taskExtension><a:taskType>{type}</a:taskType></a:taskExtension>
                  </extensionElements>
                </task>
              </process>
            </definitions>
            """;

    private static AppFilePath PathOf(string path)
    {
        Assert.True(TryCreatePath(path, out var result));
        return result;
    }

    private static TaskBindings ReadBindings(string type = "data")
    {
        var reader = new TaskBindingReader();
        reader.Read(PathOf(TaskBindingReader.Process), Process(type));
        reader.Read(PathOf(TaskBindingReader.Metadata), Metadata);
        return reader.Build();
    }

    [Fact]
    public void AppDescriptionAndBindingsCanReadTheSameDocumentsInEitherOrder()
    {
        var reader = new TaskBindingReader();
        var app = new AppDescriptionReader();
        var files = new (AppFilePath Path, string Text)[]
        {
            (PathOf("App/App.csproj"), "<Project/>"),
            (PathOf("App/Config/ApplicationMetadata.json"), Metadata),
            (PathOf(TaskBindingReader.Process), Process("Data")),
        };
        foreach (var file in files)
        {
            if (app.Needs(file.Path))
                app.Read(file.Path, file.Text);
            if (reader.Needs(file.Path))
                reader.Read(file.Path, Encoding.UTF8.GetBytes(file.Text));
        }

        var facts = reader.Build();
        Assert.IsType<ProjectDescription.WellFormed>(app.Build().AppProject);
        Assert.Equal(files[1].Path, facts.Metadata);
        Assert.Equal(files[2].Path, facts.Process);
        Assert.Null(facts.CheckDefaultDataType("Task_1", "model"));
        Assert.Equal(ReadBindings().CheckDefaultDataType("Task_1", null), facts.CheckDefaultDataType("Task_1", null));

        // A second file differing only by case is ambiguous on a case-insensitive filesystem.
        reader.Read(PathOf(TaskBindingReader.Metadata), Metadata);
        Assert.Null(facts.CheckDefaultDataType("Task_1", "model"));
        Assert.Equal(TaskSettingsIssue.MetadataUnavailable, reader.Build().CheckDefaultDataType("Task_1", "model"));
    }

    [Theory]
    [InlineData("data")]
    [InlineData("Payment")]
    [InlineData(" signing ")]
    public void RequiredTaskFailsClosedWhenBindingIsMissingOrUndeclared(string type)
    {
        var bindings = ReadBindings(type);
        Assert.Equal(TaskSettingsIssue.MissingDataType, bindings.CheckDefaultDataType("Task_1", " "));
        var edit = TaskSettings.EnsureDefaultDataType(bindings, "Task_1", "Model", null);
        Assert.Equal(new TaskSettings.Conflict(TaskSettingsIssue.UndeclaredDataType), edit);
    }

    [Fact]
    public void UnknownTaskCannotProveBindingOptional()
    {
        var bindings = ReadBindings("feedback");
        Assert.Null(bindings.CheckDefaultDataType("Task_1", null));
        Assert.Equal(TaskSettingsIssue.MissingDataType, bindings.CheckDefaultDataType("Task_2", null));
        Assert.IsType<TaskSettings.Unchanged>(TaskSettings.EnsureDefaultDataType(bindings, "Task_1", null, null));
    }

    [Theory]
    [InlineData("<definitions>")]
    [InlineData("<definitions><process/><process/></definitions>")]
    [InlineData("<!DOCTYPE definitions><definitions><process/></definitions>")]
    public void ProcessUncertaintyIsDifferentFromAnOptionalTask(string content)
    {
        var reader = new TaskBindingReader();
        reader.Read(PathOf(TaskBindingReader.Process), content);
        var bindings = reader.Build();

        Assert.Equal(TaskSettingsIssue.ProcessUnavailable, bindings.CheckDefaultDataType("Task_1", "model"));
        Assert.Null(bindings.CheckDefaultDataType(null, null));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("{")]
    [InlineData("""{"dataTypes":{}}""")]
    [InlineData("""{"dataTypes":[{"id":"model"},{"id":"model"},{}]}""")]
    public void MissingOrInvalidMetadataCannotAuthorizeARequiredBinding(string? metadata)
    {
        var reader = new TaskBindingReader();
        if (metadata is not null)
            reader.Read(PathOf(TaskBindingReader.Metadata), metadata);
        reader.Read(PathOf(TaskBindingReader.Process), Process("data"));
        var edit = TaskSettings.EnsureDefaultDataType(reader.Build(), "Task_1", "model", null);
        Assert.Equal(new TaskSettings.Conflict(TaskSettingsIssue.MetadataUnavailable), edit);
    }

    [Fact]
    public void DuplicateIdsIdentifyAllDeclarationsAndBlockEvenUnrelatedBindings()
    {
        const string metadata = """
            {"DataTypes":[
              {"id":"z"}, {"id":"a"}, {"ID":"Z"}, {"id":"a"}, {"id":"z"}, {"id":"a"}
            ]}
            """;
        var reader = new TaskBindingReader();
        reader.Read(PathOf(TaskBindingReader.Metadata), metadata);
        var bindings = reader.Build();

        Assert.Collection(
            bindings.DuplicateDataTypes,
            duplicate =>
            {
                Assert.Equal("z", duplicate.Id);
                Assert.Equal([0, 4], duplicate.Indices);
            },
            duplicate =>
            {
                Assert.Equal("a", duplicate.Id);
                Assert.Equal([1, 3, 5], duplicate.Indices);
            }
        );
        var issue = new TaskSettings.Conflict(TaskSettingsIssue.DuplicateDataTypeId);
        Assert.Equal(issue, TaskSettings.EnsureDefaultDataType(bindings, "Task_1", "a", null));
        Assert.Equal(issue, TaskSettings.EnsureDefaultDataType(bindings, "Task_1", "Z", null));
        Assert.Null(bindings.CheckDefaultDataType(null, null));

        // A second metadata file makes the entire source ambiguous. Keep the prior snapshot intact.
        reader.Read(PathOf("App/Config/ApplicationMetadata.json"), Metadata);
        Assert.Empty(reader.Build().DuplicateDataTypes);
        Assert.Equal(TaskSettingsIssue.MetadataUnavailable, reader.Build().CheckDefaultDataType("Task_1", "a"));
        Assert.Equal(2, bindings.DuplicateDataTypes.Length);
    }

    [Fact]
    public void EditsComposeWithoutAFileSystemOrAnUpgrade()
    {
        var facts = ReadBindings();
        const string original = "// settings\r\n{\r\n  \"custom\": \"A B\", // comment\r\n}\r\n";
        byte[] bytes = [.. Encoding.UTF8.Preamble, .. Encoding.UTF8.GetBytes(original)];
        var first = Assert.IsType<TaskSettings.Changed>(TaskSettings.EnsureLayoutType(bytes, "subform"));
        var second = Assert.IsType<TaskSettings.Changed>(
            TaskSettings.EnsureDefaultDataType(facts, null, "model", first.Content)
        );
        var repeated = TaskSettings.EnsureDefaultDataType(facts, null, "model", second.Content, "subform");
        Assert.IsType<TaskSettings.Unchanged>(repeated);
        const string expected =
            "// settings\r\n{\r\n  \"defaultDataType\": \"model\",\r\n  \"type\": \"subform\",\r\n  \"custom\": \"A B\", // comment\r\n}\r\n";
        Assert.Equal("\uFEFF" + expected, Encoding.UTF8.GetString(second.Content.Span));
        Assert.Equal("\uFEFF" + original, Encoding.UTF8.GetString(bytes));
    }

    [Fact]
    public void MatchingDocumentNeedsNoRewrite()
    {
        var edit = TaskSettings.EnsureDefaultDataType(
            ReadBindings(),
            "Task_1",
            "model",
            Encoding.UTF8.GetBytes(Binding)
        );
        Assert.IsType<TaskSettings.Unchanged>(edit);
    }

    [Fact]
    public void AnAbsentDocumentCanBeCreatedButAnEmptyFileIsInvalid()
    {
        var facts = ReadBindings();
        var created = TaskSettings.EnsureDefaultDataType(facts, "Task_1", "model", null);
        Assert.IsType<TaskSettings.Changed>(created);
        var empty = TaskSettings.EnsureDefaultDataType(facts, "Task_1", "model", ReadOnlyMemory<byte>.Empty);
        Assert.Equal(new TaskSettings.Conflict(TaskSettingsIssue.InvalidSettings), empty);
    }

    [Theory]
    [InlineData("""{"defaultDataType":"other"}""", TaskSettingsIssue.ConflictingValue)]
    [InlineData("""{"type":"receipt"}""", TaskSettingsIssue.ConflictingValue)]
    [InlineData("""{"defaultDataType":"model","defaultDataType":"model"}""", TaskSettingsIssue.InvalidSettings)]
    [InlineData("null", TaskSettingsIssue.InvalidSettings)]
    [InlineData("[]", TaskSettingsIssue.InvalidSettings)]
    public void AConflictCannotExposeAPartialEdit(string json, TaskSettingsIssue reason)
    {
        var edit = TaskSettings.EnsureDefaultDataType(
            ReadBindings(),
            "Task_1",
            "model",
            Encoding.UTF8.GetBytes(json),
            "subform"
        );
        Assert.Equal(new TaskSettings.Conflict(reason), edit);
    }
}
