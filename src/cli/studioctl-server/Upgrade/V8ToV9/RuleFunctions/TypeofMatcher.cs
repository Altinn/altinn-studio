using Acornima.Ast;

namespace Altinn.Studio.Cli.Upgrade.V8ToV9.RuleFunctions;

/// <summary>
/// Converts type checks after the legacy binding has normalized configured inputs to scalar values or null.
/// </summary>
internal static class TypeofMatcher
{
    internal static object? Match(BinaryExpression binary, ConversionContext context)
    {
        var op = binary.Operator.ToString();
        if (op is not ("Equality" or "StrictEquality" or "Inequality" or "StrictInequality"))
            return context.Reject(ConditionalExpressionIssue.TypeOfComparison);
        var unary = (IsTypeof(binary.Left) ? binary.Left : binary.Right) as UnaryExpression;
        var other = IsTypeof(binary.Left) ? binary.Right : binary.Left;
        if (unary == null || other is not Literal { Value: string expected })
            return context.Reject(ConditionalExpressionIssue.TypeOfLiteral);
        var type = context.GetValueType(unary.Argument);
        if (type == null)
            return context.Reject(ConditionalExpressionIssue.TypeOfOperand);
        object? equal;
        if (type is "undefined" or "null" or "object")
            equal = expected == (type == "null" ? "object" : type);
        else if (expected != type && expected != "object")
            equal = false;
        else if (context.IsDefinitelyNonNull(unary.Argument))
            equal = expected == type;
        else if (type == "string" && !context.HasSafeStringDomain(unary.Argument))
            return context.Reject(ConditionalExpressionIssue.TypeOfString);
        else
        {
            var value = context.ConvertExpression(unary.Argument);
            var function = expected == "object" ? "equals" : "notEquals";
            equal = value == null ? null : new object?[] { function, value, null };
        }
        if (equal == null)
            return null;
        return op is "Inequality" or "StrictInequality" ? new object[] { "not", equal } : equal;
    }

    internal static bool IsTypeof(Expression expression) =>
        expression is UnaryExpression unary && unary.Operator.ToString() is "TypeOf" or "typeof";
}
