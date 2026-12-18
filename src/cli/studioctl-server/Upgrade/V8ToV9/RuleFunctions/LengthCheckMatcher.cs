using Acornima.Ast;

namespace Altinn.Studio.Cli.Upgrade.V8ToV9.RuleFunctions;

/// <summary>
/// Matches .length property access and converts to stringLength function
/// </summary>
internal static class LengthCheckMatcher
{
    internal static object? Match(MemberExpression memberExpr, ConversionContext context)
    {
        if (context.GetValueType(memberExpr.Object) != "string")
        {
            return context.Reject(ConditionalExpressionIssue.NonStringLength);
        }
        if (!context.HasSafeStringDomain(memberExpr.Object))
        {
            return context.Reject(ConditionalExpressionIssue.LengthDomain);
        }

        // Convert the object being accessed (e.g., obj.value in obj.value.length)
        var targetObject = context.ConvertExpression(memberExpr.Object);
        if (targetObject == null)
        {
            return context.Reject(ConditionalExpressionIssue.LengthTarget);
        }

        return new object[] { "stringLength", targetObject };
    }
}
