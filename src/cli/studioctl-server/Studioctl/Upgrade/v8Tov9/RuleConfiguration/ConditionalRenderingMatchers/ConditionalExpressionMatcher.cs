using Acornima.Ast;

namespace Altinn.Studio.Cli.Upgrade.v8Tov9.RuleConfiguration.ConditionalRenderingMatchers;

/// <summary>
/// Matches conditional (ternary) expressions: condition ? consequent : alternate
/// Converts them to ["if", condition, consequent, "else", alternate] format
/// </summary>
internal class ConditionalExpressionMatcher : IExpressionMatcher
{
    public bool CanMatch(Expression expression)
    {
        return expression is ConditionalExpression;
    }

    public object? Match(Expression expression, ConversionContext context)
    {
        if (expression is not ConditionalExpression conditionalExpr)
            return null;

        // Convert the test condition
        var test = context.ConvertBoolean(conditionalExpr.Test);
        if (test == null)
        {
            return null;
        }

        // Convert the consequent (true branch)
        var consequent = context.WithAssumption(
            conditionalExpr.Test,
            true,
            () => context.ConvertExpression(conditionalExpr.Consequent)
        );
        if (consequent == null)
        {
            return null;
        }

        // Convert the alternate (false branch)
        var alternate = context.WithAssumption(
            conditionalExpr.Test,
            false,
            () => context.ConvertExpression(conditionalExpr.Alternate)
        );
        if (alternate == null)
        {
            return null;
        }

        // Unwrap null values if present
        var consequentValue = UnwrapNullValue(consequent);
        var alternateValue = UnwrapNullValue(alternate);

        return new object?[] { "if", test, consequentValue, "else", alternateValue };
    }

    /// <summary>
    /// Unwrap null values that were wrapped to distinguish from conversion failure
    /// </summary>
    private static object? UnwrapNullValue(object value)
    {
        // Check if this is a wrapped null (single-element array containing null)
        if (value is object?[] array && array.Length == 1 && array[0] == null)
        {
            return null;
        }
        return value;
    }
}
