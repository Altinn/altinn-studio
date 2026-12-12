using System;
using Altinn.Studio.Common.Domain.App;
using Xunit;

namespace Altinn.Studio.Common.Tests.Domain.App;

using Assert = Xunit.Assert;

public sealed class MetadataTaskIdsTests
{
    [Theory]
    [InlineData("""{"id":"a","taskId":""}""", """{"id":"a"}""")]
    [InlineData("""{"taskId": "", "id":"a"}""", """{"id":"a"}""")]
    [InlineData("""{"taskId":null,}""", """{}""")]
    [InlineData("""{"id":"a"/*,*/, /*:*/ "taskId":null}""", """{"id":"a"/*,*/ /*:*/ }""")]
    [InlineData("""{"taskId":/*a*//*b*/""/*,*/, "id":"a"}""", """{/*a*//*b*//*,*/ "id":"a"}""")]
    [InlineData("{\r\n  \"id\":\"a\",\r\n  \"taskId\":null\r\n}", "{\r\n  \"id\":\"a\"\r\n}")]
    [InlineData("{\"taskId\":null //,\n,\"id\":\"a\"}", "{ //,\n\"id\":\"a\"}")]
    public void RemovalKeepsCommentsAndSurroundingTokens(string original, string expected)
    {
        var document = Read(original);
        var text = document.ApplyTaskIdEdits([TaskIdEdit.Remove]);
        Assert.Equal(Read(expected).Source, text);
        Assert.Null(Assert.Single(Assert.IsType<MetadataBindings>(MetadataBindings.Parse(text)).DataTypes).TaskId);
    }

    [Fact]
    public void ReplacementWrapsTheExactValueTokenAndKeepsUnrelatedDeclarations()
    {
        var document = Read(
            """
            {"id":"ø🚲", "task\u0049d" :/*x*/ "Task\u005f1"},
            {"taskId":1},{"id":"b","TaskId":"b","taskIds":["b"]}
            """
        );
        var text = document.ApplyTaskIdEdits([TaskIdEdit.ReplaceWithList, TaskIdEdit.Keep, TaskIdEdit.Remove]);
        Assert.Equal(
            Read(
                """
                {"id":"ø🚲", "taskIds" :/*x*/ ["Task\u005f1"]},
                {"taskId":1},{"id":"b","taskIds":["b"]}
                """
            ).Source,
            text
        );
    }

    [Theory]
    [InlineData("""{"taskId":"a","TaskId":"b"}""")]
    [InlineData("""{"taskId":"a","taskIds":["b"]}""")]
    [InlineData("""{"taskId":""}""")]
    [InlineData("""{"taskId":null}""")]
    [InlineData("""{}""")]
    public void RejectsAnInstructionThatCannotBeAppliedToTheDeclaration(string body) =>
        Assert.Throws<ArgumentException>(() => Read(body).ApplyTaskIdEdits([TaskIdEdit.ReplaceWithList]));

    [Theory]
    [InlineData("""{"taskId":"a"}""")]
    [InlineData("""{"taskId":"a","taskIds":[]}""")]
    [InlineData("""{"taskId":"a","taskIds":["A"]}""")]
    [InlineData("""{"taskId":"a","taskIds":["b"]}""")]
    [InlineData("""{"taskId":"a","taskIds":["a",null]}""")]
    [InlineData("""{"taskId":"a","taskIds":[],"TaskIds":["a"]}""")]
    [InlineData("""{"taskId":"a","TaskId":null}""")]
    [InlineData("""{"taskId":false}""")]
    [InlineData("""{"taskId":"","taskIds":null}""")]
    public void AnInstructionCannotRemoveALegacyTaskOrHideAnAmbiguity(string item)
    {
        var original = Read($$"""{"taskId":"ok"},{{item}}""");
        Assert.Throws<ArgumentException>(() =>
            original.ApplyTaskIdEdits([TaskIdEdit.ReplaceWithList, TaskIdEdit.Remove])
        );
        Assert.Same(original.Source, original.ApplyTaskIdEdits([TaskIdEdit.Keep, TaskIdEdit.Keep]));
    }

    [Fact]
    public void RemovalChangesTheDeclarationsAndRequiresAMatchingPlan()
    {
        var original = Read("""{"taskId":"a","taskIds":["b"]}""");
        var lostTask = Read("""{"taskIds":["b"]}""");
        Assert.False(original.PreservesTaskBindings(lostTask));
        Assert.Throws<ArgumentException>(() => original.ApplyTaskIdEdits([]));
        Assert.Throws<ArgumentException>(() => original.ApplyTaskIdEdits([(TaskIdEdit)42]));
    }

    [Theory]
    [InlineData("""{"dataTypes":[],"DataTypes":[]}""")]
    [InlineData("""{"dataTypes":null}""")]
    public void InvalidArraysCannotBeEditedOrVerified(string source)
    {
        var original = Assert.IsType<MetadataBindings>(MetadataBindings.Parse(source));
        Assert.Throws<ArgumentException>(() => original.ApplyTaskIdEdits([]));
        Assert.False(original.PreservesTaskBindings(original));
        Assert.False(Read("").PreservesTaskBindings(original));
    }

    [Theory]
    [InlineData("""{"taskIds":["lost"],"TASKIDS":["effective"]}""")]
    [InlineData("""{"taskId":{"name":"lost"}}""")]
    [InlineData("""{"taskIds":["effective",{"name":"lost"}]}""")]
    [InlineData("""{"taskId":"lost","taskId":"effective"}""")]
    public void LaterChangesMustRetainShadowedAndMalformedValues(string item)
    {
        var original = Read(item);
        var revised = Read(item.Replace("lost", "other", StringComparison.Ordinal));
        Assert.Equal(new V9TaskBinding(original.DataTypes[0]), new V9TaskBinding(revised.DataTypes[0]));
        Assert.False(original.PreservesTaskBindings(revised));
        Assert.True(original.PreservesTaskBindings(Read("/* unrelated */" + item)));
    }

    [Theory]
    [InlineData("""{"taskId":1,"taskIds":2,"TaskIds":["x"]}""", """{"taskIds":1,"TaskIds":["x"],"taskId":2}""")]
    [InlineData(
        """{"taskId":["a"],"taskIds":["b"],"TaskIds":[null],"TaskId":false}""",
        """{"taskIds":["a"],"TaskIds":[null],"taskId":["b"],"TaskId":false}"""
    )]
    [InlineData("""{"taskId":1,"TaskId":2,"taskIds":["x"]}""", """{"taskId":2,"TaskId":1,"taskIds":["x"]}""")]
    [InlineData("""{"taskIds":1,"taskIds":2,"taskIds":["x"]}""", """{"taskIds":2,"taskIds":1,"taskIds":["x"]}""")]
    public void UnresolvedValuesMustStayWithTheirOwnDeclarations(string source, string candidate)
    {
        var original = Read(source);
        var revised = Read(candidate);
        Assert.Equal(new V9TaskBinding(original.DataTypes[0]), new V9TaskBinding(revised.DataTypes[0]));
        Assert.False(original.PreservesTaskBindings(revised));
    }

    [Theory]
    [InlineData("""{"id":"lost","ID":"model"}""")]
    [InlineData("""{"id":"lost","ID":"ignored","id":"model"}""")]
    [InlineData("""{"id":{"key":"lost"}}""")]
    [InlineData("""{"id":"model","ID":{"key":"lost"}}""")]
    [InlineData("""["lost"]""")]
    public void AnUnrelatedEditCannotReplaceUnresolvedDataTypeIds(string item)
    {
        var original = Read(item);
        var changed = Read(item.Replace("lost", "other", StringComparison.Ordinal));
        Assert.Equal(original.DataTypes[0].Id, changed.DataTypes[0].Id);
        Assert.False(original.PreservesTaskBindings(changed));
        Assert.True(original.PreservesTaskBindings(Read("/* unrelated */" + item)));
    }

    [Fact]
    public void ReorderingDistinctPropertiesPreservesUnresolvedValues()
    {
        var original = Read("""{"taskId":1,"taskIds":2,"TaskIds":["x"]}""");
        var revised = Read("""{"taskIds":2,"TaskIds":["x"],"taskId":1}""");
        Assert.True(original.PreservesTaskBindings(revised));
    }

    [Fact]
    public void RetiringAnEmptyScalarPreservesAnExplicitEmptyList()
    {
        var original = Read("""{"taskId":null,"taskIds":[]}""");
        var withList = Read("""{"taskIds":[]}""");
        Assert.Equal(withList.Source, original.ApplyTaskIdEdits([TaskIdEdit.Remove]));
        Assert.Equal(TaskIdsKind.Array, Assert.Single(withList.DataTypes).TaskIdsKind);
    }

    [Fact]
    public void TaskAndPdfEditsComposeInEitherOrder()
    {
        var original = Read(
            """
            {"id":"a","enablePdfCreation":true,"taskId":"Task_1"},
            {"id":"b","taskId":"T","taskIds":["T"],"enablePdfCreation":false},
            {"id":"c","taskId":"X","taskIds":["Y"]}
            """
        );
        TaskIdEdit[] edits = [TaskIdEdit.ReplaceWithList, TaskIdEdit.Remove, TaskIdEdit.Keep];
        var tasksFirst = Assert.IsType<MetadataBindings>(MetadataBindings.Parse(original.ApplyTaskIdEdits(edits)));
        var pdfFirst = Assert.IsType<MetadataBindings>(
            MetadataBindings.Parse(Assert.IsType<string>(original.RemovePdfCreation()))
        );
        Assert.True(original.PreservesTaskBindings(pdfFirst));
        var combined = pdfFirst.ApplyTaskIdEdits(edits);
        Assert.Equal(combined, tasksFirst.RemovePdfCreation());
        var updated = Assert.IsType<MetadataBindings>(MetadataBindings.Parse(combined));
        Assert.True(original.HasSameDataTypeEntries(updated));
        Assert.True(tasksFirst.PreservesTaskBindings(updated));
        Assert.Equal(["T"], updated.DataTypes[1].ListedTasks);
        Assert.Same(combined, updated.ApplyTaskIdEdits([TaskIdEdit.Keep, TaskIdEdit.Keep, TaskIdEdit.Keep]));
        Assert.Same(combined, updated.RemovePdfCreation());
    }

    private static MetadataBindings Read(string items) =>
        Assert.IsType<MetadataBindings>(MetadataBindings.Parse($$"""{"dataTypes":[{{items}}]}"""));
}
