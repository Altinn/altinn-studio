using Altinn.Studio.Cli.UpgradeV2.V8ToV9.RuleFunctions;
using Altinn.Studio.Common.Domain.App;

namespace Studioctl.Tests.UpgradeV2;

public sealed class ExpressionSimplifierTests
{
    [Fact]
    public void KnownNumericDiscriminator_RemovesUnreachableNestedChoices()
    {
        var expression = ExpressionJson.Parse(
            """
            ["if", ["and", ["greaterThanEq", ["dataModel", "choice"], 1], ["lessThanEq", ["dataModel", "choice"], 1]],
                ["if", ["and", ["greaterThanEq", ["dataModel", "choice"], 2], ["lessThanEq", ["dataModel", "choice"], 2]], 99, "else", ["dataModel", "a"]],
                "else", ["dataModel", "b"]]
            """
        );
        var expected = ExpressionJson.Parse(
            """
            ["if", ["and", ["greaterThanEq", ["dataModel", "choice"], 1], ["lessThanEq", ["dataModel", "choice"], 1]],
                ["dataModel", "a"], "else", ["dataModel", "b"]]
            """
        );

        Assert.Equal(expected, ExpressionSimplifier.Simplify(expression));
    }

    [Fact]
    public void KnownCondition_KeepsSafeDenominatorInEagerBranch()
    {
        var expression = ExpressionJson.Parse(
            """
            ["if", ["and", ["greaterThanEq", ["dataModel", "b"], 0], ["lessThanEq", ["dataModel", "b"], 0]], 0, "else",
                ["divide", ["dataModel", "a"],
                    ["if", ["and", ["greaterThanEq", ["dataModel", "b"], 0], ["lessThanEq", ["dataModel", "b"], 0]], 1, "else", ["dataModel", "b"]]]]
            """
        );

        Assert.Equal(expression, ExpressionSimplifier.Simplify(expression));
    }

    [Theory]
    [InlineData("[\"not\", [\"not\", [\"dataModel\", \"flag\"]]]")]
    [InlineData("[\"and\", [\"dataModel\", \"flag\"]]")]
    [InlineData("[\"or\", [\"dataModel\", \"flag\"]]")]
    [InlineData("[\"if\", [\"dataModel\", \"flag\"], true, \"else\", false]")]
    public void UntypedRead_KeepsBooleanConversion(string json)
    {
        var expression = ExpressionJson.Parse(json);

        Assert.Equal(expression, ExpressionSimplifier.Simplify(expression));
    }

    [Fact]
    public void Sum_RemovesRedundantPerTermNumericDefaults()
    {
        var expression = ExpressionJson.Parse(
            """
            ["plus", ["plus", ["dataModel", "a"], 0], ["plus", ["dataModel", "b"], 0]]
            """
        );
        var expected = ExpressionJson.Parse("[\"plus\", [\"dataModel\", \"a\"], [\"dataModel\", \"b\"]]");

        Assert.Equal(expected, ExpressionSimplifier.Simplify(expression));
    }

    [Fact]
    public void Addition_PreservesRightHandGrouping()
    {
        var expression = ExpressionJson.Parse("[\"plus\", 1e16, [\"plus\", -1e16, 1]]");

        Assert.Equal(expression, ExpressionSimplifier.Simplify(expression));
    }

    [Fact]
    public void Addition_PreservesTheIntermediateDoubleConversion()
    {
        var expression = ExpressionJson.Parse("[\"plus\", [\"plus\", 1e16, 1], -1e16]");
        Assert.Equal(expression, ExpressionSimplifier.Simplify(expression));
    }

    [Fact(Timeout = 10000)]
    public void DistinctConditions_DoNotExpandTheSimplificationWorkExponentially()
    {
        FormsExpression expression = new FormsExpression.Number(-1);
        for (var index = 0; index < 25; index++)
            expression = new FormsExpression.FunctionCall(
                "if",
                [
                    new FormsExpression.FunctionCall(
                        "equals",
                        [
                            new FormsExpression.FunctionCall("dataModel", [new FormsExpression.Text("a")]),
                            new FormsExpression.Number(index),
                        ]
                    ),
                    new FormsExpression.Number(index),
                    new FormsExpression.Text("else"),
                    expression,
                ]
            );
        Assert.Equal(expression, ExpressionSimplifier.Simplify(expression));
    }
}
