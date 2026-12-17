using System;
using System.Text;
using Altinn.Studio.Common.Domain;
using Altinn.Studio.Common.Domain.App;
using Xunit;

namespace Altinn.Studio.Common.Tests.Domain.App;

using Assert = Xunit.Assert;

public sealed class ApplicationMetadataWriterTests
{
    [Theory]
    [InlineData("""{"id":"a","taskId":""}""", """{"id":"a"}""")]
    [InlineData("""{"TaskId": "", "id":"a"}""", """{"id":"a"}""")]
    [InlineData("""{"taskId":null,}""", """{}""")]
    [InlineData("""{"id":"a"/*,*/, /*:*/ "taskId":null}""", """{"id":"a"/*,*/ /*:*/ }""")]
    [InlineData("""{"taskId":/*a*//*b*/""/*,*/, "id":"a"}""", """{/*a*//*b*//*,*/ "id":"a"}""")]
    [InlineData("{\r\n  \"id\":\"a\",\r\n  \"taskId\":null\r\n}", "{\r\n  \"id\":\"a\"\r\n}")]
    [InlineData("{\"taskId\":null //,\n,\"id\":\"a\"}", "{ //,\n\"id\":\"a\"}")]
    [InlineData("""{"taskId":null,"taskIds":[]}""", """{"taskIds":[]}""")]
    [InlineData("""{"taskId":{"not":"a task"},"id":"a"}""", """{"id":"a"}""")]
    public void TheV8TaskIsRemovedWithNothingElseTouched(string item, string expected)
    {
        var document = Items(item);
        var edit = document.Edit();
        Assert.True(new V8ApplicationMetadataWriter(edit).RemoveTaskId(document.DataTypes[0]));
        Assert.Equal(Items(expected).Content.Value, edit.ToContent().Value);
    }

    [Theory]
    [InlineData("""{"id":"b"},{"id":"a"}""", 1)]
    [InlineData("""42,{"Id":"a"}""", 1)]
    [InlineData("""{"id":"a"},{"id":"a","taskId":42}""", null)]
    [InlineData("""{"id":"a","ID":"a"}""", null)]
    [InlineData("""{"id":1},{"id":"A"}""", null)]
    public void OnlyOneEntryCanIdentifyTheType(string entries, int? index)
    {
        Assert.Equal(index, new V8ApplicationMetadataParser(Items(entries)).FindDataType("a")?.Index);
    }

    [Fact]
    public void OnlyTheFlagInsideTheSelectedDataTypeChanges()
    {
        const string text =
            """{"autoDeleteOnProcessEnd":false,"DataTypes":[{},{"Id":"ø","maxCount":1,"AppLogic":{"AutoDeleteOnProcessEnd":/*keep*/false,}},]}""";
        Assert.True(FormsApplicationMetadataDocument.TryParse(Encoding.UTF8.GetBytes(text), out var document, out _));
        var entry = document.DataTypes[1];
        var parser = new V9ApplicationMetadataParser(document);
        Assert.True(parser.TryParseDeletion(entry, out var max, out var enabled, out _));
        Assert.Equal(1, max);
        Assert.False(enabled);
        Assert.True(parser.TryParseDeletion(document.DataTypes[0], out _, out var missing, out _));
        Assert.Null(missing);
        var edit = document.Edit();
        new V9ApplicationMetadataWriter(edit).SetAutoDeleteOnProcessEnd(entry, true);
        Assert.Equal(text.Replace("*/false", "*/true"), edit.ToContent().Value);
    }

    [Theory]
    [InlineData("""{"maxCount":"1"}""")]
    [InlineData("""{"maxCount":1,"MaxCount":1}""")]
    [InlineData("""{"appLogic":{},"AppLogic":null}""")]
    [InlineData("""{"appLogic":{"autoDeleteOnProcessEnd":false,"AutoDeleteOnProcessEnd":true}}""")]
    [InlineData("""{"appLogic":{"autoDeleteOnProcessEnd":null}}""")]
    public void DeletionSettingsMustBeUnambiguous(string item)
    {
        var doc = Items(item);
        Assert.False(
            new V9ApplicationMetadataParser(doc).TryParseDeletion(doc.DataTypes[0], out _, out _, out var problem)
        );
        Assert.NotNull(problem);
    }

    [Fact]
    public void RemovingATaskThatIsNotWrittenChangesNothing()
    {
        var document = Items("""{"id":"a"}, 5""");
        var edit = document.Edit();
        var writer = new V8ApplicationMetadataWriter(edit);
        Assert.False(writer.RemoveTaskId(document.DataTypes[0]));
        Assert.False(writer.RemoveTaskId(document.DataTypes[1]));
        Assert.Same(document.Content, edit.ToContent());
    }

    [Theory]
    [InlineData("""{"id":"a"}""", """{"id":"a","taskIds":["Task_1", "ø\"2"]}""")]
    [InlineData(
        "{\n      \"id\": \"a\"\n    }",
        "{\n      \"id\": \"a\",\n      \"taskIds\": [\"Task_1\", \"ø\\\"2\"]\n    }"
    )]
    [InlineData("""{"id":"a","taskIds":"Task_1"}""", """{"id":"a","taskIds":["Task_1", "ø\"2"]}""")]
    [InlineData("""{"TaskIds" : null,"id":"a"}""", """{"TaskIds" : ["Task_1", "ø\"2"],"id":"a"}""")]
    [InlineData("""{"taskIds":[ "old" ],"id":"a"}""", """{"taskIds":["Task_1", "ø\"2"],"id":"a"}""")]
    public void TheV9TasksAreSetWhereTheyAreWrittenOrAddedLast(string item, string expected)
    {
        var document = Items(item);
        var edit = document.Edit();
        new V9ApplicationMetadataWriter(edit).SetTaskIds(document.DataTypes[0], ["Task_1", "ø\"2"]);
        Assert.Equal(Items(expected).Content.Value, edit.ToContent().Value);
    }

    [Fact]
    public void MovingFromTheV8TaskToTheV9TasksChangesOnePlace()
    {
        var document = Items(
            """
            {"id":"ø🚲", "taskId" :/*x*/ "Task_1"},
            {"taskId":1},{"id":"b","TaskId":"b","taskIds":["b"]}
            """
        );
        var edit = document.Edit();
        var v8 = new V8ApplicationMetadataWriter(edit);
        new V9ApplicationMetadataWriter(edit).SetTaskIds(document.DataTypes[0], ["Task_1"]);
        v8.RemoveTaskId(document.DataTypes[0]);
        v8.RemoveTaskId(document.DataTypes[2]);
        Assert.Equal(
            Items(
                """
                {"id":"ø🚲", "taskIds" :/*x*/ ["Task_1"]},
                {"taskId":1},{"id":"b","taskIds":["b"]}
                """
            ).Content.Value,
            edit.ToContent().Value
        );
    }

    [Theory]
    [InlineData("""{"id":"a","allowedContributers":null}""", """{"id":"a"}""")]
    [InlineData(
        """{"AllowedContributers":["x"],"id":"a","allowedContributors":["x"]}""",
        """{"id":"a","allowedContributors":["x"]}"""
    )]
    public void TheV8ContributorsAreRemovedWithNothingElseTouched(string item, string expected)
    {
        var document = Items(item);
        var edit = document.Edit();
        Assert.True(new V8ApplicationMetadataWriter(edit).RemoveAllowedContributors(document.DataTypes[0]));
        Assert.Equal(Items(expected).Content.Value, edit.ToContent().Value);
    }

    [Theory]
    [InlineData("""{"id":"a"}""", """{"id":"a","allowedContributors":["app:owned"]}""")]
    [InlineData("""{"allowedContributors":null,"id":"a"}""", """{"allowedContributors":["app:owned"],"id":"a"}""")]
    public void TheV9ContributorsAreSetWhereTheyAreWrittenOrAddedLast(string item, string expected)
    {
        var document = Items(item);
        var edit = document.Edit();
        new V9ApplicationMetadataWriter(edit).SetAllowedContributors(document.DataTypes[0], ["app:owned"]);
        Assert.Equal(Items(expected).Content.Value, edit.ToContent().Value);
    }

    [Fact]
    public void MovingTheContributorsToTheV9SpellingChangesOneLine()
    {
        var document = Items(
            """

                {
                  "id": "a",
                  "allowedContributers": [ "org:ttd" ],
                  "taskIds": []
                }
            """
        );
        var edit = document.Edit();
        new V9ApplicationMetadataWriter(edit).SetAllowedContributors(document.DataTypes[0], ["org:ttd"]);
        new V8ApplicationMetadataWriter(edit).RemoveAllowedContributors(document.DataTypes[0]);
        Assert.Equal(
            Items(
                """

                    {
                      "id": "a",
                      "allowedContributors": [ "org:ttd" ],
                      "taskIds": []
                    }
                """
            ).Content.Value,
            edit.ToContent().Value
        );
    }

    [Fact]
    public void AByteOrderMarkAndLineEndingsStay()
    {
        const string before = "﻿{\r\n  \"dataTypes\": [\r\n    {\"id\":\"a\",\"taskId\":\"T\"}\r\n  ]\r\n}\r\n";
        const string after = "﻿{\r\n  \"dataTypes\": [\r\n    {\"id\":\"a\",\"taskIds\":[\"T\"]}\r\n  ]\r\n}\r\n";
        Assert.True(FormsApplicationMetadataDocument.TryParse(Encoding.UTF8.GetBytes(before), out var document, out _));
        var edit = document.Edit();
        new V9ApplicationMetadataWriter(edit).SetTaskIds(document.DataTypes[0], ["T"]);
        new V8ApplicationMetadataWriter(edit).RemoveTaskId(document.DataTypes[0]);
        Assert.Equal(Encoding.UTF8.GetBytes(after), edit.ToContent().Encode());
    }

    [Fact]
    public void AWriterDoesNotChooseBetweenTwoPlaces()
    {
        var document = Items(
            """{"taskId":"a","TaskId":"b","taskIds":[],"TASKIDS":[],"allowedContributers":[],"ALLOWEDCONTRIBUTERS":[],"allowedContributors":[],"AllowedContributors":[]}"""
        );
        var edit = document.Edit();
        var entry = document.DataTypes[0];
        var (v8, v9) = (new V8ApplicationMetadataWriter(edit), new V9ApplicationMetadataWriter(edit));
        Assert.Throws<InvalidOperationException>(() => v8.RemoveTaskId(entry));
        Assert.Throws<InvalidOperationException>(() => v9.SetTaskIds(entry, ["a"]));
        Assert.Throws<InvalidOperationException>(() => v8.RemoveAllowedContributors(entry));
        Assert.Throws<InvalidOperationException>(() => v9.SetAllowedContributors(entry, ["a"]));
        Assert.Same(document.Content, edit.ToContent());
    }

    [Fact]
    public void AWriterChangesOnlyTheDocumentItsEditCameFrom()
    {
        var (one, other) = (Items("""{"taskId":"a"}, 5"""), Items("""{"taskId":"a"}"""));
        var edit = one.Edit();
        var v9 = new V9ApplicationMetadataWriter(edit);
        Assert.Throws<ArgumentException>(() => new V8ApplicationMetadataWriter(edit).RemoveTaskId(other.DataTypes[0]));
        Assert.Throws<ArgumentException>(() => v9.SetTaskIds(other.DataTypes[0], []));
        Assert.Throws<InvalidOperationException>(() => v9.SetTaskIds(one.DataTypes[1], []));
    }

    [Theory]
    [InlineData("""{"id":"a"}""", """{"id":"a","allowedContentTypes":["text/plain", "application/pdf"]}""")]
    [InlineData(
        """{"id":"a","allowedContentTypes":["application/json"]}""",
        """{"id":"a","allowedContentTypes":["text/plain", "application/pdf"]}"""
    )]
    [InlineData(
        """{"id":"a","allowedContentTypes":["text/plain"]}""",
        """{"id":"a","allowedContentTypes":["text/plain","application/pdf"]}"""
    )]
    [InlineData(
        """{"id":"a","allowedContentTypes":[ "text/plain", /* kept */ ]}""",
        """{"id":"a","allowedContentTypes":[ "text/plain", "application/pdf", /* kept */ ]}"""
    )]
    [InlineData(
        "{\n  \"id\": \"a\",\n  \"allowedContentTypes\": [\n    \"text/plain\"\n  ]\n}",
        "{\n  \"id\": \"a\",\n  \"allowedContentTypes\": [\n    \"text/plain\",\n    \"application/pdf\"\n  ]\n}"
    )]
    [InlineData(
        """{"id":"a","allowedContentTypes":["text/plain", "application/pdf"]}""",
        """{"id":"a","allowedContentTypes":["text/plain", "application/pdf"]}"""
    )]
    public void TheContentTypesAreSetAndAListThatIsExtendedKeepsWhatIsWritten(string item, string expected)
    {
        var document = Items(item);
        var edit = document.Edit();
        new V9ApplicationMetadataWriter(edit).SetAllowedContentTypes(
            document.DataTypes[0],
            ["text/plain", "application/pdf"]
        );
        Assert.Equal(Items(expected).Content.Value, edit.ToContent().Value);
    }

    private static FormsApplicationMetadataDocument Items(string items)
    {
        var text = TextContent.From($$"""{"dataTypes":[{{items}}]}""");
        Assert.True(FormsApplicationMetadataDocument.TryParse(text.Encode(), out var document, out _));
        return document;
    }

    [Theory]
    [InlineData(
        "{\r\n    \"id\": \"ttd/app\",\r\n    \"dataTypes\": [\r\n        { \"id\": \"model\" }\r\n    ]\r\n}\r\n",
        "{\r\n    \"id\": \"ttd/app\",\r\n    \"dataTypes\": [\r\n        { \"id\": \"model\" }\r\n    ],\r\n    \"onProcessEnd\": { \"confirm\": true }\r\n}\r\n"
    )]
    [InlineData(
        """{ "id": "ttd/app", "onProcessEnd": null }""",
        """{ "id": "ttd/app", "onProcessEnd": { "confirm": true } }"""
    )]
    [InlineData(
        """{ "id": "ttd/app", "onProcessEnd": {} }""",
        """{ "id": "ttd/app", "onProcessEnd": {"confirm": true} }"""
    )]
    [InlineData(
        "{\n  \"id\": \"ttd/app\",\n  \"onProcessEnd\": {\n    \"delete\": false\n  }\n}",
        "{\n  \"id\": \"ttd/app\",\n  \"onProcessEnd\": {\n    \"delete\": false,\n    \"confirm\": true\n  }\n}"
    )]
    [InlineData("""{ "OnProcessEnd": { "Confirm": false } }""", """{ "OnProcessEnd": { "Confirm": true } }""")]
    public void ConfirmingAtProcessEndIsSetWhereItIsWrittenOrAddedLast(string text, string expected)
    {
        Assert.True(
            FormsApplicationMetadataDocument.TryParse(TextContent.From(text).Encode(), out var document, out _)
        );
        var edit = document.Edit();

        new V9ApplicationMetadataWriter(edit).SetConfirmOnProcessEnd(true);

        Assert.Equal(expected, edit.ToContent().Value);
    }

    [Theory]
    [InlineData("""{ "onProcessEnd": true }""")]
    [InlineData("""{ "onProcessEnd": { "confirm": true, "confirm": false } }""")]
    public void ConfirmingIsNotSetWhereTheApplicationDoesNotParse(string text)
    {
        Assert.True(
            FormsApplicationMetadataDocument.TryParse(TextContent.From(text).Encode(), out var document, out _)
        );

        Assert.Throws<InvalidOperationException>(() =>
            new V9ApplicationMetadataWriter(document.Edit()).SetConfirmOnProcessEnd(true)
        );
    }

    [Fact]
    public void EnablePdfCreationIsRemovedFromRootAndDataTypesWithoutTouchingCommentsOrNestedObjects()
    {
        const string source = """
            {
              /* commented out
                "enablePdfCreation": true,
              */
              "dataTypes": [
                {"id":"a", "e\u006eablePdfCreation":/*note*/true, "maxCount":2},
                {"enablePdfCreation":false, "id":"b", "extra":{"enablePdfCreation":true}},
              ],
              "title": "\"enablePdfCreation\": true",
              "EnablePdfCreation": true
            }
            """;
        const string expected = """
            {
              /* commented out
                "enablePdfCreation": true,
              */
              "dataTypes": [
                {"id":"a", /*note*/ "maxCount":2},
                {"id":"b", "extra":{"enablePdfCreation":true}},
              ],
              "title": "\"enablePdfCreation\": true"
            }
            """;
        Assert.True(
            FormsApplicationMetadataDocument.TryParse(TextContent.From(source).Encode(), out var document, out _)
        );
        var edit = document.Edit();
        var writer = new V8ApplicationMetadataWriter(edit);

        Assert.True(writer.RemoveEnablePdfCreation());
        Assert.True(writer.RemoveEnablePdfCreation(document.DataTypes[0]));
        Assert.True(writer.RemoveEnablePdfCreation(document.DataTypes[1]));

        var updated = edit.ToContent().Value;
        Assert.Equal(expected, updated);

        Assert.True(
            FormsApplicationMetadataDocument.TryParse(TextContent.From(updated).Encode(), out var second, out _)
        );
        var secondEdit = second.Edit();
        var secondWriter = new V8ApplicationMetadataWriter(secondEdit);
        Assert.False(secondWriter.RemoveEnablePdfCreation());
        Assert.False(secondWriter.RemoveEnablePdfCreation(second.DataTypes[0]));
        Assert.False(secondWriter.RemoveEnablePdfCreation(second.DataTypes[1]));
        Assert.Same(second.Content, secondEdit.ToContent());
    }

    [Theory]
    [InlineData("""{"enablePdfCreation":true,"dataTypes":[{"enablePdfCreation":false}]}""", """{"dataTypes":[{}]}""")]
    [InlineData("{\r\n  \"id\":\"a\",\r\n  \"enablePdfCreation\":true\r\n}\r\n", "{\r\n  \"id\":\"a\"\r\n}\r\n")]
    public void RemovingEnablePdfCreationPreservesOtherPropertiesAndLineEndings(string source, string expected)
    {
        Assert.True(
            FormsApplicationMetadataDocument.TryParse(TextContent.From(source).Encode(), out var document, out _)
        );
        var edit = document.Edit();
        var writer = new V8ApplicationMetadataWriter(edit);
        writer.RemoveEnablePdfCreation();
        foreach (var dataType in document.DataTypes)
        {
            writer.RemoveEnablePdfCreation(dataType);
        }

        Assert.Equal(expected, edit.ToContent().Value);
    }

    [Theory]
    [InlineData(
        "{\n  \"id\": \"ttd/myapp\",\n  \"eFormidling\": {\n    \"receiver\": \"910075918\"\n  },\n  \"dataTypes\": []\n}",
        "{\n  \"id\": \"ttd/myapp\",\n  \"dataTypes\": []\n}"
    )]
    [InlineData("""{"eFormidling": {}, "dataTypes": []}""", """{"dataTypes": []}""")]
    [InlineData("""{"id": "ttd/test", "eFormidling": null}""", """{"id": "ttd/test" }""")]
    public void EFormidlingIsRemovedWithoutTouchingOtherProperties(string source, string expected)
    {
        Assert.True(
            FormsApplicationMetadataDocument.TryParse(TextContent.From(source).Encode(), out var document, out _)
        );
        var edit = document.Edit();
        Assert.True(new V8ApplicationMetadataWriter(edit).RemoveEFormidling());
        var updated = edit.ToContent().Value;
        Assert.Equal(expected, updated);

        Assert.True(
            FormsApplicationMetadataDocument.TryParse(TextContent.From(updated).Encode(), out var second, out _)
        );
        var secondEdit = second.Edit();
        Assert.False(new V8ApplicationMetadataWriter(secondEdit).RemoveEFormidling());
        Assert.Same(second.Content, secondEdit.ToContent());
    }

    [Fact]
    public void TheCountsAndTheRequiredActionsOfADataTypeAreReadAsTheAppReadsThem()
    {
        var document = Items(
            """{"id":"a"},{"id":"b","MinCount":1,"maxCount":3,"actionRequiredToRead":"read","ActionRequiredToWrite":" "},{"id":"c","minCount":"1"},{"id":"d","actionRequiredToRead":1},{"id":"e","maxCount":1,"maxCount":2}"""
        );
        var parser = new V9ApplicationMetadataParser(document);

        Assert.True(parser.TryParseAccess(document.DataTypes[0], out var none, out _));
        Assert.Equal(
            (0, 0, null, null),
            (none.MinCount, none.MaxCount, none.ActionRequiredToRead, none.ActionRequiredToWrite)
        );
        Assert.True(parser.TryParseAccess(document.DataTypes[1], out var written, out _));
        Assert.Equal(
            (1, 3, "read", null),
            (written.MinCount, written.MaxCount, written.ActionRequiredToRead, written.ActionRequiredToWrite)
        );
        Assert.False(parser.TryParseAccess(document.DataTypes[2], out _, out var count));
        Assert.Equal((AppFileProblemKind.WrongType, "/dataTypes/2/minCount"), (count.Kind, count.Path));
        Assert.False(parser.TryParseAccess(document.DataTypes[3], out _, out var action));
        Assert.Equal((AppFileProblemKind.WrongType, "/dataTypes/3/actionRequiredToRead"), (action.Kind, action.Path));
        Assert.False(parser.TryParseAccess(document.DataTypes[4], out _, out var repeated));
        Assert.Equal(AppFileProblemKind.Repeated, repeated.Kind);
    }

    [Fact]
    public void ACountAndARequiredActionAreSetInPlaceOfWhatIsWrittenOrAdded()
    {
        var document = Items("""{"id":"a","minCount":0,"ActionRequiredToRead":null},{"id":"b"}""");
        var edit = document.Edit();
        var writer = new V9ApplicationMetadataWriter(edit);

        writer.SetMinCount(document.DataTypes[0], 1);
        writer.SetActionRequiredToRead(document.DataTypes[0], "read \"it\"");
        writer.SetActionRequiredToWrite(document.DataTypes[0], "write");
        writer.SetMinCount(document.DataTypes[1], 2);

        Assert.Equal(
            Items(
                """{"id":"a","minCount":1,"ActionRequiredToRead":"read \"it\"","actionRequiredToWrite":"write"},{"id":"b","minCount":2}"""
            ).Content.Value,
            edit.ToContent().Value
        );
    }

    [Fact]
    public void AnAppOwnedDataTypeIsAddedAfterTheOnesTheFileHas()
    {
        var document = Items("""{"id":"a"}""");
        var edit = document.Edit();

        new V9ApplicationMetadataWriter(edit).AddAppOwnedDataType("b", ["Task_1"], "read", "write", 3);

        var after = Items(
            """{"id":"a"},{ "id": "b", "allowedContentTypes": ["application/json"], "allowedContributors": ["app:owned"], "actionRequiredToRead": "read", "actionRequiredToWrite": "write", "taskIds": ["Task_1"], "maxCount": 3, "minCount": 0 }"""
        );
        Assert.Equal(after.Content.Value, edit.ToContent().Value);
        var parser = new V9ApplicationMetadataParser(after);
        Assert.True(parser.TryParse(after.DataTypes[1], out var added, out _));
        Assert.Equal(
            ("b", "Task_1", "app:owned"),
            (added.Id, added.TaskIds!.Value[0], added.AllowedContributors!.Value[0])
        );
        Assert.True(parser.TryParseAccess(after.DataTypes[1], out var access, out _));
        Assert.Equal(
            (0, 3, "read", "write"),
            (access.MinCount, access.MaxCount, access.ActionRequiredToRead, access.ActionRequiredToWrite)
        );
    }
}
