using System;
using System.Text;
using Altinn.Studio.Common.AppTesting;
using Altinn.Studio.Common.Domain.App;
using Xunit;

namespace Altinn.Studio.Common.AppEditing.Tests;

using Assert = Xunit.Assert;

public sealed class TaskSettingsTests : AppSource
{
    private const string Binding = """{"defaultDataType":"model"}""";

    private static TaskBindings ReadBindings(string type = "data")
    {
        var app = TaskBindingApps.SingleTask(type);
        var reader = new TaskBindingReader();
        foreach (var path in app.Paths)
        {
            Assert.True(TryCreatePath(path, out var file));
            if (reader.Needs(file))
            {
                reader.Read(file, app.ReadBytes(path));
            }
        }

        return reader.Build();
    }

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
