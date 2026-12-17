using Acornima.Ast;

namespace Altinn.Studio.Cli.Upgrade.V8ToV9.RuleFunctions;

/// <summary>
/// Matches property access expressions (e.g., obj.value, obj.field) and converts them to dataModel lookups
/// </summary>
internal static class PropertyAccessMatcher
{
    internal static object? Match(MemberExpression memberExpr, ConversionContext context)
    {
        if (context.TryGetInputName(memberExpr, out var propertyName))
        {
            if (context.InputParams.TryGetValue(propertyName, out var dataModelPath))
                return new object[] { "dataModel", dataModelPath };
            return new object?[] { null };
        }

        if (memberExpr is { Computed: false, Property: Identifier { Name: "length" } })
            return LengthCheckMatcher.Match(memberExpr, context);
        var propertyPath = ExtractPropertyPath(memberExpr);
        return context.Reject(ConditionalExpressionIssue.PropertyAccess, propertyPath);
    }

    private static string ExtractPropertyPath(MemberExpression memberExpr)
    {
        var parts = new List<string>();

        var current = memberExpr;
        while (current != null)
        {
            if (current.Property is Identifier propId)
            {
                parts.Insert(0, propId.Name);
            }

            if (current.Object is Identifier objId)
            {
                parts.Insert(0, objId.Name);
                break;
            }
            else if (current.Object is MemberExpression memberObj)
            {
                current = memberObj;
            }
            else
            {
                break;
            }
        }

        return string.Join(".", parts);
    }
}
