using Acornima.Ast;

namespace Altinn.Studio.Cli.Upgrade.v8Tov9.RuleConfiguration.ConditionalRenderingMatchers;

/// <summary>
/// Matches parenthesized expressions and unwraps them
/// </summary>
internal class ParenthesizedExpressionMatcher : IExpressionMatcher
{
    public bool CanMatch(Expression expression)
    {
        return expression is ParenthesizedExpression;
    }

    public object? Match(Expression expression, ConversionContext context)
    {
        if (expression is not ParenthesizedExpression parenExpr)
            return null;

        // Just convert the inner expression
        return context.ConvertExpression(parenExpr.Expression);
    }
}
