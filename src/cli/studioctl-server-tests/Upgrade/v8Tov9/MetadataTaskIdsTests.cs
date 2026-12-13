using Altinn.Studio.Cli.Upgrade.v8Tov9;
using Altinn.Studio.Common.Domain.App;

namespace Studioctl.Tests.Upgrade.v8Tov9;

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
        Assert.Null(
            Assert
                .Single(Assert.IsType<FormsApplicationMetadata>(FormsApplicationMetadata.Parse(text)).DataTypes)
                .TaskId
        );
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
    [InlineData("""{"taskId":"a","taskIds":["b"]}""")]
    [InlineData("""{"taskId":"a","TaskId":null}""")]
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
    [InlineData("""{"taskIds":["lost"],"TASKIDS":["effective"]}""")]
    [InlineData("""{"taskId":{"name":"lost"}}""")]
    public void LaterChangesMustRetainShadowedAndMalformedValues(string item)
    {
        var original = Read(item);
        var revised = Read(item.Replace("lost", "other", StringComparison.Ordinal));
        Assert.Equal(new V9TaskBinding(original.DataTypes[0]), new V9TaskBinding(revised.DataTypes[0]));
        Assert.False(original.PreservesTaskBindings(revised));
        Assert.True(original.PreservesTaskBindings(Read("/* unrelated */" + item)));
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
        var tasksFirst = Assert.IsType<FormsApplicationMetadata>(
            FormsApplicationMetadata.Parse(original.ApplyTaskIdEdits(edits))
        );
        var pdfFirst = Assert.IsType<FormsApplicationMetadata>(
            FormsApplicationMetadata.Parse(Assert.IsType<string>(original.RemovePdfCreation()))
        );
        Assert.True(original.PreservesTaskBindings(pdfFirst));
        var combined = pdfFirst.ApplyTaskIdEdits(edits);
        Assert.Equal(combined, tasksFirst.RemovePdfCreation());
        var updated = Assert.IsType<FormsApplicationMetadata>(FormsApplicationMetadata.Parse(combined));
        Assert.True(original.HasSameDataTypeEntries(updated));
        Assert.True(tasksFirst.PreservesTaskBindings(updated));
        Assert.Equal(["T"], updated.DataTypes[1].ListedTasks);
        Assert.Same(combined, updated.ApplyTaskIdEdits([TaskIdEdit.Keep, TaskIdEdit.Keep, TaskIdEdit.Keep]));
        Assert.Same(combined, updated.RemovePdfCreation());
    }

    private static FormsApplicationMetadata Read(string items) =>
        Assert.IsType<FormsApplicationMetadata>(FormsApplicationMetadata.Parse($$"""{"dataTypes":[{{items}}]}"""));
}
