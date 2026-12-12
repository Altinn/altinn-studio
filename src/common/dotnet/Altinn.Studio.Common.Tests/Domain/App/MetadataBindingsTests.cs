using System.Linq;
using Altinn.Studio.Common.AppTesting;
using Altinn.Studio.Common.Domain.App;
using Xunit;

namespace Altinn.Studio.Common.Tests.Domain.App;

using Assert = Xunit.Assert;

public sealed class MetadataBindingsTests
{
    [Fact]
    public void AbsentInvalidAndEmptyCollectionsHaveDifferentMeanings()
    {
        Assert.Null(MetadataBindings.Parse("[]"));
        Assert.Null(MetadataBindings.Parse("""{"dataTypes":["""));
        Assert.True(MetadataBindings.Parse("{}") is { HasDataTypes: false, HasInvalidDataTypes: false });
        Assert.True(
            MetadataBindings.Parse("""{"dataTypes":{}}""") is { HasDataTypes: false, HasInvalidDataTypes: true }
        );
        Assert.True(
            MetadataBindings.Parse("""{"dataTypes":[]}""")
                is { HasDataTypes: true, HasInvalidDataTypes: false, DataTypes.Count: 0 }
        );
    }

    [Fact]
    public void ReadsPdfFlagsAndBackendCreationSettingsUsingTheAppsPropertyMatching()
    {
        var metadata = MetadataBindings.Parse(
            """
            {
              "enablePdfCreation": false,
              "DataTypes": [{
                "enablePdfCreation": false, "EnablePdfCreation": true,
                "AppLogic": {
                  "ClassRef": "App.Form", "AutoCreate": true,
                  "shadowFields": {"SaveToDataType": "shadow"}
                }
              }]
            }
            """
        );

        Assert.NotNull(metadata);
        Assert.True(metadata.PdfCreation is { Enabled: false, IsRepeated: false });
        var binding = Assert.Single(metadata.DataTypes);
        Assert.True(binding.PdfCreation is { Enabled: true, IsRepeated: true });
        Assert.True(
            binding.AppLogic
                is { IsInvalid: false, ClassRef: "App.Form", AutoCreate: true, SaveShadowFieldsTo: "shadow" }
        );
    }

    [Theory]
    [InlineData("""{"appLogic":true}""")]
    [InlineData("""{"appLogic":{}, "APPLOGIC":null}""")]
    [InlineData("""{"appLogic":{"classRef":"A", "ClassRef":"B"}}""")]
    [InlineData("""{"appLogic":{"autoCreate":"true"}}""")]
    [InlineData("""{"appLogic":{"shadowFields":{"saveToDataType":"a", "saveToDataType":"b"}}}""")]
    public void RetainsAmbiguousBackendCreationSettings(string item)
    {
        var metadata = MetadataBindings.Parse($$"""{"dataTypes":[{{item}}]}""");
        Assert.NotNull(metadata);
        Assert.True(Assert.Single(metadata.DataTypes).AppLogic?.IsInvalid);
    }

    [Fact]
    public void KeepsEachPositionAndReportsTheLastDeclaration()
    {
        var metadata = MetadataBindings.Parse(
            """
            {
              "dataTypes": [{ "id": "shadowed" }],
              "DATATYPES": [
                null, { "taskId": "no-id" }, { "id": "model" },
                { "ID": "other", "id": "model", "taskId": "first", "TaskId": "second",
                  "TASKIDS": ["other"], "taskIds": ["task", "Task", "task"] },
              ],
            }
            """
        );
        Assert.NotNull(metadata);
        Assert.True(metadata.HasDuplicateDataTypes);
        var entries = metadata.DataTypes;
        Assert.Equal(4, entries.Count);
        Assert.False(entries[0].IsObject);
        Assert.True(entries[1].IsObject);
        Assert.Null(entries[1].Id);
        Assert.Null(V9TaskIdFinding.Check(entries[1]));
        Assert.Equal("model", entries[2].Id);
        Assert.True(entries[3].HasDuplicateId);
        Assert.True(entries[3].HasDuplicateTaskIds);
        Assert.Equal(["first", "second"], entries[3].TaskIdDeclarations.Select(item => item.Value));
        Assert.Equal(["task", "Task", "task"], entries[3].ListedTasks);
        var finding = V9TaskIdFinding.Check(entries[3]);
        Assert.NotNull(finding);
        Assert.Equal("model", finding.DataTypeId);
        Assert.Equal("second", finding.TaskId);
        Assert.Equal("ALTINNAPP0604", finding.Code);
    }

    [Fact]
    public void LocationsReferToTheOriginalUtf16TextIncludingEscapesAndComments()
    {
        const string source = """
            { "dataTypes": [{ "id": "blå🌐", /* before */ "t\u0061skId" : /* after */ "T\u0061sk" }] }
            """;
        var metadata = MetadataBindings.Parse(source);
        Assert.NotNull(metadata);
        Assert.Same(source, metadata.Source);
        var entry = Assert.Single(metadata.DataTypes);
        var declaration = Assert.Single(entry.TaskIdDeclarations);
        Assert.Equal(", /* before */ ", source[declaration.PreviousEnd..declaration.Start]);
        Assert.Equal("\"t\\u0061skId\"", source[declaration.Start..declaration.NameEnd]);
        Assert.Equal(" : /* after */ ", source[declaration.NameEnd..declaration.ValueStart]);
        var finding = V9TaskIdFinding.Check(entry);
        Assert.NotNull(finding);
        Assert.Equal("\"T\\u0061sk\"", source[finding.Start..finding.End]);
        Assert.Equal("Task", finding.TaskId);
        Assert.Equal("ALTINNAPP0603", finding.Code);
    }

    [Theory]
    [InlineData("\"\"", "String")]
    [InlineData("null", "Null")]
    [InlineData("false", "Invalid")]
    [InlineData("""{"taskId": "nested"}""", "Invalid")]
    public void PreservesTheShapeOfAnUnboundScalar(string value, string kind)
    {
        var binding = ParseSingle($$"""{"dataTypes":[{ "taskId": {{value}}, "id": "model" }]}""");
        Assert.Equal(kind, binding.TaskId?.Kind.ToString());
        Assert.Null(new V8TaskBinding(binding).TaskId);
        Assert.Null(V9TaskIdFinding.Check(binding));
    }

    [Theory]
    [InlineData("null", "Null", "ALTINNAPP0603")]
    [InlineData("false", "Invalid", "ALTINNAPP0603")]
    [InlineData("[]", "Array", "ALTINNAPP0604")]
    [InlineData("[null]", "ArrayWithNulls", "ALTINNAPP0604")]
    [InlineData("[{}]", "InvalidArray", "ALTINNAPP0604")]
    public void AnExplicitListNeverFallsBackToTheScalar(string value, string kind, string code)
    {
        var binding = ParseSingle($$"""{"dataTypes":[{ "id":"model", "taskId":"Task_1", "taskIds":{{value}} }]}""");
        Assert.Equal(kind, binding.TaskIdsKind.ToString());
        Assert.Empty(new V9TaskBinding(binding).TaskIds);
        Assert.Equal(code, V9TaskIdFinding.Check(binding)?.Code);
    }

    [Fact]
    public void KeepsValidNamesAndLocationsFromAPartlyUnreadableList()
    {
        const string text = """{"dataTypes":[{"taskIds": ["one", 42, null, "two", {}]}]}""";
        var binding = ParseSingle(text);
        Assert.Equal(TaskIdsKind.InvalidArray, binding.TaskIdsKind);
        Assert.Equal(["one", "two"], binding.ListedTasks);
        Assert.False(new V9TaskBinding(binding).IsReadable);
        var references = binding.TaskIds;
        Assert.NotNull(references);
        Assert.Equal(["\"one\"", "null", "\"two\""], references.Value.Select(r => text[r.Start..r.End]));
    }

    [Fact]
    public void AVersionReadsOnlyItsOwnPropertyFromTheSameDocument()
    {
        var legacy = Binding(TaskBindingApps.Legacy);
        Assert.Equal(TaskIdsKind.Missing, legacy.TaskIdsKind);
        Assert.Empty(legacy.ListedTasks);
        Assert.Equal("Task_1", new V8TaskBinding(legacy).TaskId);
        Assert.False(new V9TaskBinding(legacy).IsTaskBound);
        Assert.Empty(new V9TaskBinding(legacy).TaskIds);
        Assert.Equal("Task_1", new V8TaskBinding(Binding(TaskBindingApps.Commented)).TaskId);
        Assert.Equal("Task_2", new V8TaskBinding(Binding(TaskBindingApps.Duplicate)).TaskId);
        Assert.Null(new V8TaskBinding(Binding(TaskBindingApps.EmptyTaskId)).TaskId);

        var conflicting = Binding(TaskBindingApps.Conflicting);
        Assert.Equal("Task_1", new V8TaskBinding(conflicting).TaskId);
        var target = new V9TaskBinding(conflicting);
        Assert.True(target.IsTaskBound);
        Assert.True(target.IsBoundTo("Task_2"));
        Assert.False(target.IsBoundTo("task_2"));
        Assert.False(target.IsBoundTo("Task_1"));
        Assert.False(target.IsBoundTo(null));

        static DataTypeBinding Binding(TestApp app)
        {
            var metadata = MetadataBindings.Parse(app.ReadText(AppPaths.Metadata));
            Assert.NotNull(metadata);
            return Assert.Single(metadata.DataTypes);
        }
    }

    [Theory]
    [InlineData("""{"taskId":null,"taskIds":null}""", true, true)]
    [InlineData("""{"taskId":3,"taskIds":[]}""", false, true)]
    [InlineData("""{"taskId":"A","taskIds":["A",1,null]}""", true, false)]
    [InlineData("""{"taskId":"A","taskIds":false}""", true, false)]
    [InlineData("""{"taskIds":["A"]}""", true, true)]
    [InlineData("null", false, false)]
    public void EachViewChecksTheShapeOfItsOwnProperty(string item, bool v8, bool v9)
    {
        var binding = ParseSingle($$"""{"dataTypes":[{{item}}]}""");
        Assert.Equal(v8, new V8TaskBinding(binding).IsReadable);
        Assert.Equal(v9, new V9TaskBinding(binding).IsReadable);
    }

    [Fact]
    public void AListWithANullReferenceIsBoundButCannotMatchTheNullTask()
    {
        var binding = ParseSingle("""{"dataTypes":[{"taskId":"A","taskIds":[null]}]}""");
        var taskList = new V9TaskBinding(binding);
        Assert.True(taskList.IsReadable);
        Assert.True(taskList.IsTaskBound);
        Assert.Empty(taskList.TaskIds);
        Assert.False(taskList.IsBoundTo(null));
        Assert.False(taskList.IsBoundTo("A"));
    }

    private static DataTypeBinding ParseSingle(string text) =>
        Assert.Single(Assert.IsType<MetadataBindings>(MetadataBindings.Parse(text)).DataTypes);
}
