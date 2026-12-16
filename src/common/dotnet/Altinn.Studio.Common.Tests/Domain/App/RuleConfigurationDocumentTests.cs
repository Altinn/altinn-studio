using System;
using System.Linq;
using Altinn.Studio.Common.Domain;
using Altinn.Studio.Common.Domain.App;
using Xunit;

namespace Altinn.Studio.Common.Tests.Domain.App;

using Assert = Xunit.Assert;

public sealed class RuleConfigurationDocumentTests
{
    private static FormsRuleConfigurationDocument Document(string text)
    {
        Assert.True(FormsRuleConfigurationDocument.TryParse(TextContent.From(text), out var document, out _));
        return document;
    }

    // Each rule as its id and what is written under it.
    private static FormsRuleConfigurationDocument Rules(params (string Id, string Rule)[] rules) =>
        Document(
            "{\"data\":{\"conditionalRendering\":{"
                + string.Join(",", rules.Select(rule => Quoted(rule.Id) + ":" + rule.Rule))
                + "}}}"
        );

    private static string Quoted(string id) => "\"" + id + "\"";

    [Fact]
    public void ADocumentGivesTheRulesOfBothKindsAsPlacesInTheOrderTheyAreWritten()
    {
        var document = Document(
            """
            {
              "data": {
                "ruleConnection": { "sum": {} },
                // the rules of when components are hidden
                "conditionalRendering": {
                  "first": {},
                  "second": {},
                },
              },
            }
            """
        );

        Assert.Empty(document.Problems);
        Assert.Equal(["first", "second"], document.ConditionalRendering.Select(rule => rule.Id));
        Assert.Equal([6, 7], document.ConditionalRendering.Select(rule => rule.Range.Start.Line));
        Assert.Equal(["sum"], document.DataProcessing.Select(rule => rule.Id));
    }

    [Theory]
    [InlineData("""{}""")]
    [InlineData("""{"data":null}""")]
    [InlineData("""{"data":{"conditionalRendering":null,"ruleConnection":null}}""")]
    [InlineData("""{"Data":{"conditionalRendering":{"a":{}}}}""")]
    [InlineData("""{"data":{"ConditionalRendering":{"a":{}}}}""")]
    public void ADocumentWithoutRulesHasNoneAndNoProblem(string text)
    {
        var document = Document(text);

        Assert.Empty(document.ConditionalRendering);
        Assert.Empty(document.DataProcessing);
        Assert.Empty(document.Problems);
    }

    [Theory]
    [InlineData("""{"data":{},"data":{}}""", "Repeated /data")]
    [InlineData("""{"data":[]}""", "WrongType /data")]
    [InlineData(
        """{"data":{"conditionalRendering":{},"conditionalRendering":{}}}""",
        "Repeated /data/conditionalRendering"
    )]
    [InlineData("""{"data":{"conditionalRendering":[]}}""", "WrongType /data/conditionalRendering")]
    [InlineData("""{"data":{"ruleConnection":""}}""", "WrongType /data/ruleConnection")]
    public void RulesThatCannotBeFoundAreAProblemOfTheDocument(string text, string expected)
    {
        var document = Document(text);

        Assert.Empty(document.ConditionalRendering);
        var problem = Assert.Single(document.Problems);
        Assert.Equal(expected, $"{problem.Kind} {problem.Path}");
    }

    [Fact]
    public void V8ParsesARuleAsTheAppFrontendReadsIt()
    {
        var document = Rules(
            (
                "hide",
                """
                {
                  "selectedFunction": "isYes",
                  "inputParams": { "value": "model.answer", "row": "model.group{0}.field" },
                  "selectedAction": "Hide",
                  "selectedFields": { "a": "first", "b": "child{0}", "c": "first" },
                  "repeatingGroup": { "groupId": "group" }
                }
                """
            ),
            ("show", """{"selectedFunction":"always","inputParams":"","selectedAction":"show","selectedFields":{}}"""),
            ("other", """{"selectedFunction":"always","selectedAction":"Reveal"}""")
        );
        var parser = new V8RuleConfigurationParser(document);

        Assert.True(parser.TryParse(document.ConditionalRendering[0], out V8ConditionalRendering? hide, out _));
        Assert.True(parser.TryParse(document.ConditionalRendering[1], out V8ConditionalRendering? show, out _));
        Assert.True(parser.TryParse(document.ConditionalRendering[2], out V8ConditionalRendering? other, out _));

        Assert.Equal(("hide", "isYes", false), (hide.Id, hide.Function, hide.Shows));
        Assert.Equal(
            ["value model.answer", "row model.group{0}.field"],
            hide.Inputs.Select(input => input.Name + " " + input.Field)
        );
        Assert.Equal(["first", "child"], hide.Components);
        Assert.Equal((true, 0, 0), (show.Shows, show.Inputs.Count, show.Components.Count));
        Assert.False(other.Shows);
    }

    [Theory]
    [InlineData("a", """[]""", "WrongType /data/conditionalRendering/a")]
    [InlineData("a/b", """{"selectedFields":{}}""", "Missing /data/conditionalRendering/a~1b/selectedFunction")]
    [InlineData("a", """{"selectedFunction":""}""", "Missing /data/conditionalRendering/a/selectedFunction")]
    [InlineData("a", """{"selectedFunction":7}""", "WrongType /data/conditionalRendering/a/selectedFunction")]
    [InlineData(
        "a",
        """{"selectedFunction":"f","selectedAction":true}""",
        "WrongType /data/conditionalRendering/a/selectedAction"
    )]
    [InlineData(
        "a",
        """{"selectedFunction":"f","inputParams":{"v":1}}""",
        "WrongType /data/conditionalRendering/a/inputParams/v"
    )]
    [InlineData(
        "a",
        """{"selectedFunction":"f","inputParams":{"v":"x","v":"y"}}""",
        "Repeated /data/conditionalRendering/a/inputParams/v"
    )]
    [InlineData(
        "a",
        """{"selectedFunction":"f","selectedFields":["x"]}""",
        "WrongType /data/conditionalRendering/a/selectedFields"
    )]
    [InlineData(
        "a",
        """{"selectedFunction":"f","selectedFields":{},"selectedFields":{}}""",
        "Repeated /data/conditionalRendering/a/selectedFields"
    )]
    public void ARuleThatCannotBeReadIsAProblemAndDoesNotKeepTheOthersFromBeingParsed(
        string id,
        string rule,
        string expected
    )
    {
        var document = Rules((id, rule), ("next", """{"selectedFunction":"f"}"""));
        var parser = new V8RuleConfigurationParser(document);

        Assert.False(parser.TryParse(document.ConditionalRendering[0], out V8ConditionalRendering? _, out var problem));
        Assert.Equal(expected, $"{problem.Kind} {problem.Path}");
        Assert.True(parser.TryParse(document.ConditionalRendering[1], out V8ConditionalRendering? _, out _));
    }

    [Fact]
    public void ARuleWrittenTwiceUnderItsIdIsAProblemEachTime()
    {
        var document = Rules(("a", """{"selectedFunction":"f"}"""), ("a", """{"selectedFunction":"g"}"""));
        var parser = new V8RuleConfigurationParser(document);

        Assert.All(
            document.ConditionalRendering,
            rule =>
                Assert.False(
                    parser.TryParse(rule, out V8ConditionalRendering? _, out var problem)
                        || problem.Kind != AppFileProblemKind.Repeated
                )
        );
    }

    [Fact]
    public void AWriterRemovesARuleOfEitherKindAndLeavesTheRestAsWritten()
    {
        var document = Document(
            """
            {
              "data": {
                "ruleConnection": {
                  "sum": { "selectedFunction": "sum" },
                  "keep": { "selectedFunction": "copy" }
                },
                "conditionalRendering": {
                  // converted
                  "hide": { "selectedFunction": "isYes" }
                }
              }
            }
            """
        );
        var edit = document.Edit();
        var writer = new V8RuleConfigurationWriter(edit);

        writer.RemoveRule(document.DataProcessing[0]);
        writer.RemoveRule(document.ConditionalRendering[0]);

        Assert.True(FormsRuleConfigurationDocument.TryParse(edit.ToContent(), out var changed, out _));
        Assert.Empty(changed.ConditionalRendering);
        Assert.Equal(["keep"], changed.DataProcessing.Select(rule => rule.Id));
        Assert.Contains(
            "\"keep\": { \"selectedFunction\": \"copy\" }",
            edit.ToContent().Value,
            StringComparison.Ordinal
        );
    }

    [Fact]
    public void AWriterMakesARuleNoLongerHideAComponentInAnyRowAndLeavesTheOthers()
    {
        var document = Rules(
            (
                "hide",
                """{ "selectedFunction": "isYes", "selectedFields": { "a": "details", "b": "gone", "c": "details[{0}]" } }"""
            )
        );
        var edit = document.Edit();

        new V8RuleConfigurationWriter(edit).RemoveComponent(document.ConditionalRendering[0], "details");

        Assert.True(FormsRuleConfigurationDocument.TryParse(edit.ToContent(), out var changed, out _));
        Assert.True(
            new V8RuleConfigurationParser(changed).TryParse(
                changed.ConditionalRendering[0],
                out V8ConditionalRendering? rule,
                out _
            )
        );
        Assert.Equal(["gone"], rule.Components);
        Assert.Contains("\"selectedFunction\": \"isYes\"", edit.ToContent().Value, StringComparison.Ordinal);
    }

    [Fact]
    public void AParserAndAWriterTakeOnlyRulesOfTheirOwnDocument()
    {
        var document = Rules(("a", """{"selectedFunction":"f"}"""));
        var other = Rules(("a", """{"selectedFunction":"f"}"""));

        Assert.Throws<ArgumentException>(() =>
            new V8RuleConfigurationParser(document).TryParse(
                other.ConditionalRendering[0],
                out V8ConditionalRendering? _,
                out _
            )
        );
        Assert.Throws<ArgumentException>(() =>
            new V8RuleConfigurationParser(document).TryParse(
                other.ConditionalRendering[0],
                out V8DataProcessingRule? _,
                out _
            )
        );
        Assert.Throws<ArgumentException>(() =>
            new V8RuleConfigurationWriter(document.Edit()).RemoveRule(other.ConditionalRendering[0])
        );
        Assert.Throws<ArgumentException>(() =>
            new V8RuleConfigurationWriter(document.Edit()).RemoveComponent(other.ConditionalRendering[0], "a")
        );
    }

    [Fact]
    public void V8ParsesADataProcessingRuleWithInputsAndOutputs()
    {
        var document = Document(
            """
            {
              "data": {
                "ruleConnection": {
                  "sum": {
                    "selectedFunction": "sum",
                    "inputParams": { "a": "model.a", "b": "model.b" },
                    "outParams": { "outParam0": "model.total" }
                  },
                  "empty": {
                    "selectedFunction": "zero",
                    "inputParams": "",
                    "outParams": {}
                  }
                }
              }
            }
            """
        );
        var parser = new V8RuleConfigurationParser(document);

        Assert.True(parser.TryParse(document.DataProcessing[0], out V8DataProcessingRule? sum, out _));
        Assert.True(parser.TryParse(document.DataProcessing[1], out V8DataProcessingRule? empty, out _));

        Assert.Equal(("sum", "sum"), (sum.Id, sum.Function));
        Assert.Equal(["a model.a", "b model.b"], sum.Inputs.Select(input => input.Name + " " + input.Field));
        Assert.Equal(["outParam0 model.total"], sum.Outputs.Select(output => output.Name + " " + output.Field));
        Assert.Empty(empty.Inputs);
        Assert.Empty(empty.Outputs);
    }

    [Theory]
    [InlineData("a", """[]""", "WrongType /data/ruleConnection/a")]
    [InlineData("a", """{}""", "Missing /data/ruleConnection/a/selectedFunction")]
    [InlineData("a", """{"selectedFunction":""}""", "Missing /data/ruleConnection/a/selectedFunction")]
    [InlineData(
        "a",
        """{"selectedFunction":"f","outParams":{"outParam0":1}}""",
        "WrongType /data/ruleConnection/a/outParams/outParam0"
    )]
    [InlineData(
        "a",
        """{"selectedFunction":"f","inputParams":{"x":"1","x":"2"}}""",
        "Repeated /data/ruleConnection/a/inputParams/x"
    )]
    public void ADataProcessingRuleThatCannotBeReadIsAProblem(string id, string rule, string expected)
    {
        var document = Document(
            "{\"data\":{\"ruleConnection\":{" + Quoted(id) + ":" + rule + ",\"next\":{\"selectedFunction\":\"f\"}}}}"
        );
        var parser = new V8RuleConfigurationParser(document);

        Assert.False(parser.TryParse(document.DataProcessing[0], out V8DataProcessingRule? _, out var problem));
        Assert.Equal(expected, $"{problem.Kind} {problem.Path}");
        Assert.True(parser.TryParse(document.DataProcessing[1], out V8DataProcessingRule? _, out _));
    }
}
