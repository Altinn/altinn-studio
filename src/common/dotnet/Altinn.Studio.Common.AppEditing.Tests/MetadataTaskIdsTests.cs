using System;
using Altinn.Studio.Common.Domain.App;
using Xunit;

namespace Altinn.Studio.Common.AppEditing.Tests;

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
        var text = MetadataTaskIds.Apply(document, [TaskIdEdit.Remove]);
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
        var text = MetadataTaskIds.Apply(document, [TaskIdEdit.ReplaceWithList, TaskIdEdit.Keep, TaskIdEdit.Remove]);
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
    [InlineData("""{"taskId":null}""")]
    [InlineData("""{}""")]
    public void RejectsAnInstructionThatCannotBeAppliedToTheDeclaration(string body) =>
        Assert.Throws<ArgumentException>(() => MetadataTaskIds.Apply(Read(body), [TaskIdEdit.ReplaceWithList]));

    private static MetadataBindings Read(string items) =>
        Assert.IsType<MetadataBindings>(MetadataBindings.Parse($$"""{"dataTypes":[{{items}}]}"""));
}
