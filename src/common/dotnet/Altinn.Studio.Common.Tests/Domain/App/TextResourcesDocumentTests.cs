using System;
using System.Linq;
using System.Text;
using Altinn.Studio.Common.Domain;
using Altinn.Studio.Common.Domain.App;
using Xunit;

namespace Altinn.Studio.Common.Tests.Domain.App;

using Assert = Xunit.Assert;

public sealed class TextResourcesDocumentTests
{
    private static FormsTextResourcesDocument Document(string text)
    {
        Assert.True(FormsTextResourcesDocument.TryParse(TextContent.From(text), out var document, out _));
        return document;
    }

    [Theory]
    [InlineData("\r\n")]
    [InlineData("\r")]
    [InlineData("\n")]
    public void RepeatedIdsKeepTheirOrderAndPhysicalLines(string newline)
    {
        var document = Document(
            """{"Resources":[/*"""
                + newline
                + "*/"
                + newline
                + """{"\u0069d":"first.key"},{"ID":"second"},{"Id":"second"}]}"""
        );
        var parser = new FormsTextResourcesParser(document);
        Assert.Equal(
            ["first.key", "second", "second"],
            document.Resources.Select(entry =>
            {
                Assert.Equal(3, entry.Range.Start.Line);
                Assert.True(parser.TryParse(entry, out var resource, out _));
                return resource.Id;
            })
        );
    }

    [Fact]
    public void ADocumentGivesTheResourcesAsPlacesInTheOrderTheyAreWritten()
    {
        var document = Document(
            """
            {
              "language": "nb",
              "resources": [
                { "id": "a", "value": "A" },
                { "id": "b", "value": "B" }
              ]
            }
            """
        );

        Assert.Empty(document.Problems);
        Assert.Equal([0, 1], document.Resources.Select(resource => resource.Index));
        Assert.Equal([4, 5], document.Resources.Select(resource => resource.Range.Start.Line));
    }

    [Theory]
    [InlineData("""{"language":"nb"}""")]
    [InlineData("""{"resources":null}""")]
    [InlineData("""{"resources":[]}""")]
    public void ADocumentWithoutResourcesHasNoneAndNoProblem(string text)
    {
        var document = Document(text);

        Assert.Empty(document.Resources);
        Assert.Empty(document.Problems);
    }

    [Theory]
    [InlineData("""{"resources":[],"Resources":[]}""", nameof(AppFileProblemKind.Repeated))]
    [InlineData("""{"resources":{}}""", nameof(AppFileProblemKind.WrongType))]
    public void AListThatCannotBeFoundIsAProblemOfTheDocument(string text, string kind)
    {
        var document = Document(text);

        Assert.Empty(document.Resources);
        var problem = Assert.Single(document.Problems);
        Assert.Equal((kind, "/resources"), (problem.Kind.ToString(), problem.Path));
    }

    [Fact]
    public void AFileThatIsNotAJsonObjectHasNoDocument()
    {
        Assert.False(FormsTextResourcesDocument.TryParse(TextContent.From("[]"), out _, out var notObject));
        Assert.IsType<AppFileError.NotAnObject>(notObject);
        Assert.False(FormsTextResourcesDocument.TryParse(TextContent.From("{"), out _, out var notJson));
        Assert.IsType<AppFileError.NotJson>(notJson);
        Assert.False(FormsTextResourcesDocument.TryParse([0xFF], out _, out var notUtf8));
        Assert.IsType<AppFileError.NotUtf8>(notUtf8);
    }

    [Theory]
    [InlineData("""{"id":"a","value":"A"}""", "a", "A")]
    [InlineData("""{"ID":"a","Value":"A","variables":[]}""", "a", "A")]
    [InlineData("""{"id":"a"}""", "a", null)]
    [InlineData("""{"id":"a","value":null}""", "a", null)]
    [InlineData("""{"id":"","value":""}""", "", "")]
    public void AResourceParsesIntoItsIdAndText(string resource, string id, string? value)
    {
        var document = Document($$"""{"resources":[{{resource}}]}""");

        Assert.True(new FormsTextResourcesParser(document).TryParse(document.Resources[0], out var parsed, out _));
        Assert.Equal((id, value), (parsed.Id, parsed.Value));
    }

    [Theory]
    [InlineData("""{"value":"A"}""", nameof(AppFileProblemKind.Missing), "/resources/1/id")]
    [InlineData("""{"id":null}""", nameof(AppFileProblemKind.Missing), "/resources/1/id")]
    [InlineData("""{"id":7}""", nameof(AppFileProblemKind.WrongType), "/resources/1/id")]
    [InlineData("""{"id":"a","Id":"b"}""", nameof(AppFileProblemKind.Repeated), "/resources/1/id")]
    [InlineData("""{"id":"a","value":7}""", nameof(AppFileProblemKind.WrongType), "/resources/1/value")]
    [InlineData("""{"id":"a","value":"A","value":"B"}""", nameof(AppFileProblemKind.Repeated), "/resources/1/value")]
    [InlineData("""7""", nameof(AppFileProblemKind.WrongType), "/resources/1")]
    public void AResourceThatDoesNotParseGivesAProblemAndDoesNotKeepTheOthersBack(
        string resource,
        string kind,
        string path
    )
    {
        var document = Document($$"""{"resources":[{"id":"first"},{{resource}},{"id":"last"}]}""");
        var parser = new FormsTextResourcesParser(document);

        Assert.False(parser.TryParse(document.Resources[1], out _, out var problem));
        Assert.Equal((kind, path), (problem.Kind.ToString(), problem.Path));
        Assert.True(parser.TryParse(document.Resources[0], out var first, out _));
        Assert.True(parser.TryParse(document.Resources[2], out var last, out _));
        Assert.Equal(("first", "last"), (first.Id, last.Id));
    }

    [Theory]
    [InlineData("""{"id":"old","value":"A"}""", """{"id":"new","value":"A"}""")]
    [InlineData("""{ "value": "A", /* the id */ "Id" : "old" }""", """{ "value": "A", /* the id */ "Id" : "new" }""")]
    [InlineData("""{"value":"A"}""", """{"value":"A","id":"new"}""")]
    public void AnIdIsWrittenWithNothingElseTouched(string resource, string expected)
    {
        var document = Document($$"""{"resources":[{{resource}}]}""");
        var edit = document.Edit();

        new FormsTextResourcesWriter(edit).SetId(document.Resources[0], "new");

        Assert.Equal($$"""{"resources":[{{expected}}]}""", edit.ToContent().Value);
    }

    [Fact]
    public void AResourceIsRemovedWithItsLineAndNothingElseTouched()
    {
        var document = Document(
            "{\r\n  \"language\": \"nb\",\r\n  \"resources\": [\r\n    { \"id\": \"a\" }, // first\r\n    { \"id\": \"b\" },\r\n    { \"id\": \"c\" }\r\n  ]\r\n}\r\n"
        );
        var edit = document.Edit();
        var writer = new FormsTextResourcesWriter(edit);

        writer.Remove(document.Resources[1]);
        writer.Remove(document.Resources[1]);

        Assert.Equal(
            "{\r\n  \"language\": \"nb\",\r\n  \"resources\": [\r\n    { \"id\": \"a\" }, // first\r\n    { \"id\": \"c\" }\r\n  ]\r\n}\r\n",
            edit.ToContent().Value
        );
    }

    [Fact]
    public void WritersOfOneEditChangeTheFileTogetherAndKeepTheByteOrderMark()
    {
        byte[] bytes =
        [
            0xEF,
            0xBB,
            0xBF,
            .. Encoding.UTF8.GetBytes("""{"resources":[{"id":"a"},{"id":"b"},{"id":"c"}]}"""),
        ];
        Assert.True(FormsTextResourcesDocument.TryParse(bytes, out var document, out _));
        var edit = document.Edit();
        var writer = new FormsTextResourcesWriter(edit);

        writer.Remove(document.Resources[0]);
        writer.SetId(document.Resources[2], "d");

        var content = edit.ToContent();
        Assert.True(content.HasBom);
        Assert.Equal("""{"resources":[{"id":"b"},{"id":"d"}]}""", content.Value);
    }

    [Fact]
    public void AWriterRefusesAPlaceWrittenTwiceAndAPlaceInAnotherDocument()
    {
        var document = Document("""{"resources":[{"id":"a","id":"b"}]}""");
        var other = Document("""{"resources":[{"id":"a"}]}""");
        var writer = new FormsTextResourcesWriter(document.Edit());

        Assert.Throws<InvalidOperationException>(() => writer.SetId(document.Resources[0], "c"));
        Assert.Throws<ArgumentException>(() => writer.SetId(other.Resources[0], "c"));
        Assert.Throws<ArgumentException>(() => writer.Remove(other.Resources[0]));
        Assert.Throws<ArgumentException>(() =>
            new FormsTextResourcesParser(document).TryParse(other.Resources[0], out _, out _)
        );
    }
}
