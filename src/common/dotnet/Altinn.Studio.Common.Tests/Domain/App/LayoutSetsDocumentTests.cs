using System.Linq;
using Altinn.Studio.Common.Domain;
using Altinn.Studio.Common.Domain.App;
using Xunit;

namespace Altinn.Studio.Common.Tests.Domain.App;

using Assert = Xunit.Assert;

public sealed class LayoutSetsDocumentTests
{
    private static FormsLayoutSetsDocument Document(string text)
    {
        Assert.True(FormsLayoutSetsDocument.TryParse(TextContent.From(text), out var document, out _));
        return document;
    }

    [Fact]
    public void V8ParsesEachLayoutSetAndOneThatCannotBeReadDoesNotKeepTheOthersFromBeingParsed()
    {
        var document = Document(
            """
            {
              "sets": [
                { "id": "form", "dataType": "model", "tasks": ["Task_1", "Task_2"] },
                { "id": 7 },
                { "id": "sub", "type": "subform" },
              ],
            }
            """
        );
        var parser = new V8LayoutSetsParser(document);

        Assert.Empty(document.Problems);
        Assert.True(parser.TryParse(document.Sets[0], out var form, out _));
        Assert.False(parser.TryParse(document.Sets[1], out _, out var problem));
        Assert.True(parser.TryParse(document.Sets[2], out var subform, out _));

        Assert.Equal(
            ("form", "model", null, "Task_1 Task_2"),
            (form.Id, form.DataType, form.Type, string.Join(" ", form.Tasks))
        );
        Assert.Equal("WrongType /sets/1/id", $"{problem.Kind} {problem.Path}");
        Assert.Equal(("sub", null, "subform", 0), (subform.Id, subform.DataType, subform.Type, subform.Tasks.Count));
    }

    [Theory]
    [InlineData("""{"id":""}""", "Missing /sets/0/id")]
    [InlineData("""{"id":"a","dataType":1}""", "WrongType /sets/0/dataType")]
    [InlineData("""{"id":"a","tasks":"Task_1"}""", "WrongType /sets/0/tasks")]
    [InlineData("""{"id":"a","tasks":[1]}""", "WrongType /sets/0/tasks/0")]
    [InlineData("""{"id":"a","id":"b"}""", "Repeated /sets/0/id")]
    [InlineData("""[]""", "WrongType /sets/0")]
    public void ALayoutSetThatCannotBeReadIsAProblem(string set, string expected)
    {
        var document = Document("{\"sets\":[" + set + "]}");

        Assert.False(new V8LayoutSetsParser(document).TryParse(document.Sets[0], out _, out var problem));
        Assert.Equal(expected, $"{problem.Kind} {problem.Path}");
    }

    [Theory]
    [InlineData("""{"sets":{}}""", "WrongType /sets")]
    [InlineData("""{"sets":[],"sets":[]}""", "Repeated /sets")]
    public void LayoutSetsThatCannotBeFoundAreAProblemOfTheDocument(string text, string expected)
    {
        var document = Document(text);

        Assert.Empty(document.Sets);
        Assert.Equal(expected, document.Problems.Select(problem => $"{problem.Kind} {problem.Path}").Single());
    }
}
