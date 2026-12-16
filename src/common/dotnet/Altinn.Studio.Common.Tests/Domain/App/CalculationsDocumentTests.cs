using System;
using System.Linq;
using System.Text;
using Altinn.Studio.Common.Domain;
using Altinn.Studio.Common.Domain.App;
using Xunit;

namespace Altinn.Studio.Common.Tests.Domain.App;

using Assert = Xunit.Assert;

public sealed class CalculationsDocumentTests
{
    private static FormsCalculationsDocument Document(string text)
    {
        Assert.True(FormsCalculationsDocument.TryParse(TextContent.From(text), out var document, out _));
        return document;
    }

    [Theory]
    [InlineData("""{"calculations":{"a":{"expression":1},"b":{"expression":2}}}""")]
    [InlineData("""{"Calculations":[{"field":"a","expression":1},{"field":"b","expression":2}]}""")]
    public void ADocumentGivesTheCalculationsInTheOrderTheyAreWrittenAsAnObjectOrAList(string text)
    {
        var document = Document(text);

        Assert.Empty(document.Problems);
        Assert.Equal([0, 1], document.Calculations.Select(calculation => calculation.Index));
    }

    [Theory]
    [InlineData("""{"calculations":{},"Calculations":[]}""", nameof(AppFileProblemKind.Repeated))]
    [InlineData("""{"calculations":null}""", nameof(AppFileProblemKind.WrongType))]
    [InlineData("""{"calculations":"a"}""", nameof(AppFileProblemKind.WrongType))]
    public void CalculationsThatCannotBeFoundAreAProblemOfTheDocument(string text, string kind)
    {
        var document = Document(text);

        Assert.Empty(document.Calculations);
        var problem = Assert.Single(document.Problems);
        Assert.Equal($"{kind} /calculations", $"{problem.Kind} {problem.Path}");
    }

    [Theory]
    [InlineData("""{"calculations":{"a":{"expression":["dataModel","b"]}}}""", "a")]
    [InlineData("""{"calculations":{" ":{"expression":1,"Expression":null}}}""", " ")]
    [InlineData("""{"calculations":{"a":{"expression":1,"field":"b"}}}""", "a")]
    public void V8ParsesACalculationAsTheFieldItIsWrittenUnder(string text, string field)
    {
        var document = Document(text);

        Assert.True(new V8CalculationsParser(document).TryParse(document.Calculations[0], out var calculation, out _));
        Assert.Equal(field, calculation.Field);
    }

    [Theory]
    [InlineData("""{"calculations":{"a":null}}""", "Missing /calculations/a")]
    [InlineData("""{"calculations":{"a/b":["dataModel","b"]}}""", "WrongType /calculations/a~1b")]
    [InlineData("""{"calculations":{"a":{}}}""", "Missing /calculations/a/expression")]
    [InlineData("""{"calculations":{"a":{"expression":null}}}""", "Missing /calculations/a/expression")]
    [InlineData("""{"calculations":{"a":{"Expression":1}}}""", "Missing /calculations/a/expression")]
    [InlineData("""{"calculations":{"a":{"expression":1,"expression":2}}}""", "Repeated /calculations/a/expression")]
    [InlineData("""{"calculations":[{"field":"a","expression":1}]}""", "WrongType /calculations")]
    public void V8GivesAProblemForACalculationItDoesNotRead(string text, string problem)
    {
        var document = Document(text);

        Assert.False(new V8CalculationsParser(document).TryParse(document.Calculations[0], out _, out var found));
        Assert.Equal(problem, $"{found.Kind} {found.Path}");
    }

    [Theory]
    [InlineData("""{"calculations":[{"field":"a","expression":1}]}""", "a")]
    [InlineData("""{"calculations":[{"Field":"a","Expression":["argv",0],"description":"x"}]}""", "a")]
    public void V9ParsesACalculationAsTheFieldItNames(string text, string field)
    {
        var document = Document(text);
        var parser = new V9CalculationsParser(document);

        Assert.True(parser.TryParseList(out _));
        Assert.True(parser.TryParse(document.Calculations[0], out var calculation, out _));
        Assert.Equal(field, calculation.Field);
    }

    [Theory]
    [InlineData("""{"calculations":[null]}""", "WrongType /calculations/0")]
    [InlineData("""{"calculations":[{"expression":1}]}""", "Missing /calculations/0/field")]
    [InlineData("""{"calculations":[{"field":" ","expression":1}]}""", "WrongType /calculations/0/field")]
    [InlineData("""{"calculations":[{"field":1,"expression":1}]}""", "WrongType /calculations/0/field")]
    [InlineData("""{"calculations":[{"field":"a"}]}""", "Missing /calculations/0/expression")]
    [InlineData("""{"calculations":[{"field":"a","expression":null}]}""", "Missing /calculations/0/expression")]
    [InlineData("""{"calculations":{"a":{"expression":1}}}""", "WrongType /calculations")]
    public void V9GivesAProblemForACalculationItDoesNotRead(string text, string problem)
    {
        var document = Document(text);

        Assert.False(new V9CalculationsParser(document).TryParse(document.Calculations[0], out _, out var found));
        Assert.Equal(problem, $"{found.Kind} {found.Path}");
    }

    [Theory]
    [InlineData("""{"$schema":"x"}""", "Missing /calculations")]
    [InlineData("""{"calculations":{}}""", "WrongType /calculations")]
    [InlineData("""{"calculations":null}""", "WrongType /calculations")]
    public void V9ReadsNoFileWithoutAListOfCalculations(string text, string problem)
    {
        Assert.False(new V9CalculationsParser(Document(text)).TryParseList(out var found));
        Assert.Equal(problem, $"{found.Kind} {found.Path}");
    }

    [Theory]
    [InlineData(
        """{"calculations":{"a":{"expression":1},"b": { "expression":2 }}}""",
        """{"calculations":[{"field": "a","expression":1},{ "field": "b", "expression":2 }]}"""
    )]
    [InlineData(
        "{\r\n\t\"calculations\": {\r\n\t\t\"a\": {\r\n\t\t\t// why\r\n\t\t\t\"expression\": 1\r\n\t\t}\r\n\t}\r\n}",
        "{\r\n\t\"calculations\": [\r\n\t\t{\r\n\t\t\t\"field\": \"a\",\r\n\t\t\t// why\r\n\t\t\t\"expression\": 1\r\n\t\t}\r\n\t]\r\n}"
    )]
    [InlineData(
        """{"calculations":{"a":{"expression":1,"field":"b"}}}""",
        """{"calculations":[{"expression":1,"field":"a"}]}"""
    )]
    [InlineData("""{"calculations":{}}""", """{"calculations":[]}""")]
    [InlineData("""{"$schema":"x"}""", """{"$schema":"x","calculations":[]}""")]
    public void V9WritesTheCalculationsAsAListWithWhatIsWrittenInThem(string text, string expected)
    {
        var document = Document(text);
        var edit = document.Edit();
        var v8 = new V8CalculationsParser(document);

        new V9CalculationsWriter(edit).SetCalculations([
            .. document.Calculations.Select(calculation =>
                v8.TryParse(calculation, out var parsed, out _)
                    ? (calculation, parsed.Field)
                    : throw new InvalidOperationException()
            ),
        ]);

        Assert.Equal(expected, edit.ToContent().Value);
        Assert.True(new V9CalculationsParser(Document(expected)).TryParseList(out _));
    }

    [Theory]
    [InlineData("""{"expression":1}""", false)]
    [InlineData("""{"expression":1,"Field":"a"}""", false)]
    [InlineData("""{"expression":1,"field":"a","Field":"b"}""", true)]
    [InlineData("""{"expression":1,"field":"a","field":"a"}""", true)]
    public void V9CountsFieldNamesWithoutRegardToCaseBeforeWritingAList(string calculation, bool repeated)
    {
        var document = Document("{\"calculations\":{\"a\":" + calculation + "}}");

        Assert.Equal(repeated, V9CalculationsParser.HasRepeatedField(Assert.Single(document.Calculations)));
    }

    [Fact]
    public void V9WritesNoBlankFieldAndOnlyTheCalculationsOfTheDocument()
    {
        var document = Document("""{"calculations":{"a":{"expression":1}}}""");
        var writer = new V9CalculationsWriter(document.Edit());

        Assert.Throws<ArgumentException>(() => writer.SetCalculations([(document.Calculations[0], " ")]));
        Assert.Throws<ArgumentException>(() => writer.SetCalculations([]));
        var other = Document("""{"calculations":{"a":{"expression":1}}}""");
        Assert.Throws<ArgumentException>(() => writer.SetCalculations([(other.Calculations[0], "a")]));
    }

    [Fact]
    public void TheByteOrderMarkStays()
    {
        byte[] bytes = [.. Encoding.UTF8.GetPreamble(), .. """{"calculations":{"a":{"expression":1}}}"""u8.ToArray()];
        Assert.True(FormsCalculationsDocument.TryParse(bytes, out var document, out _));
        var edit = document.Edit();

        new V9CalculationsWriter(edit).SetCalculations([(document.Calculations[0], "a")]);

        Assert.Equal(
            [.. Encoding.UTF8.GetPreamble(), .. """{"calculations":[{"field": "a","expression":1}]}"""u8.ToArray()],
            edit.ToContent().Encode()
        );
    }

    [Fact]
    public void V9ReadsTheExpressionOfACalculationAndRejectsInvalidExpressions()
    {
        var document = Document(
            """{"calculations":[{"field":"a","expression":["plus",["dataModel","b"],1]},{"field":"c","expression":{}}]}"""
        );
        var parser = new V9CalculationsParser(document);

        Assert.True(parser.TryParse(document.Calculations[0], out var good, out _));
        Assert.Equal(
            new FormsExpression.FunctionCall(
                "plus",
                [
                    new FormsExpression.FunctionCall("dataModel", [new FormsExpression.Text("b")]),
                    new FormsExpression.Number(1),
                ]
            ),
            good.Expression
        );
        Assert.False(parser.TryParse(document.Calculations[1], out _, out var problem));
        Assert.Equal("WrongType /calculations/1/expression", $"{problem.Kind} {problem.Path}");
    }

    [Fact]
    public void V9AppendsCalculationsToAnEmptyOrExistingList()
    {
        Assert.True(FormsCalculationsDocument.TryParse(FormsCalculationsDocument.Empty, out var empty, out _));
        var createdEdit = empty.Edit();
        new V9CalculationsWriter(createdEdit).AddCalculation(
            "total",
            new FormsExpression.FunctionCall("plus", [new FormsExpression.Number(1), new FormsExpression.Number(2)])
        );

        Assert.True(FormsCalculationsDocument.TryParse(createdEdit.ToContent(), out var created, out _));
        var createdParser = new V9CalculationsParser(created);
        Assert.True(createdParser.TryParseList(out _));
        Assert.True(createdParser.TryParse(Assert.Single(created.Calculations), out var first, out _));
        Assert.Equal("total", first.Field);
        Assert.Equal(
            new FormsExpression.FunctionCall("plus", [new FormsExpression.Number(1), new FormsExpression.Number(2)]),
            first.Expression
        );

        var existingEdit = created.Edit();
        new V9CalculationsWriter(existingEdit).AddCalculation("other", new FormsExpression.Number(3));
        Assert.True(FormsCalculationsDocument.TryParse(existingEdit.ToContent(), out var updated, out _));
        Assert.Equal(2, updated.Calculations.Count);
    }
}
