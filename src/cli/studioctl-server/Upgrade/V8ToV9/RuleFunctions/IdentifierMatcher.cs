using Acornima.Ast;

namespace Altinn.Studio.Cli.Upgrade.V8ToV9.RuleFunctions;

/// <summary>
/// Resolves a reference to the input object or a global constant.
/// </summary>
internal static class IdentifierMatcher
{
    internal static object? Match(Identifier identifier, ConversionContext context)
    {
        var varName = identifier.Name;
        if (varName == context.ObjectParameterName)
            return true;

        // Local declarations and destructuring have already been substituted by the parser.
        if (!context.GlobalConstants.TryGetValue(varName, out var constant))
            return null;
        return constant ?? new object?[] { null };
    }
}
