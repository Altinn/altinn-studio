using Acornima.Ast;

namespace Altinn.Studio.Cli.Upgrade.v8Tov9.RuleConfiguration.ConditionalRenderingMatchers;

/// <summary>
/// Resolves a reference to the input object or a global constant.
/// </summary>
internal class IdentifierMatcher : IExpressionMatcher
{
    public bool CanMatch(Expression expression)
    {
        return expression is Identifier;
    }

    public object? Match(Expression expression, ConversionContext context)
    {
        if (expression is not Identifier identifier)
            return null;

        var varName = identifier.Name;
        if (varName == context.ObjectParameterName)
            return true;

        // Local declarations and destructuring have already been substituted by the parser.
        if (!context.GlobalConstants.TryGetValue(varName, out var constant))
            return null;
        return constant ?? new object?[] { null };
    }
}
