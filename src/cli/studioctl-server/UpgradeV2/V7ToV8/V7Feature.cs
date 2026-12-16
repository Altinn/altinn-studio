using Altinn.Studio.Cli.UpgradeV2.Forms;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Altinn.Studio.Cli.UpgradeV2.V7ToV8;

/// <summary>Which method implements an app feature, and how to extend its parameter list.</summary>
internal static class V7Feature
{
    public static bool Implements(
        MethodDeclarationSyntax method,
        string feature,
        SemanticModel? semantics,
        CSharpNames names
    )
    {
        if (method.Parent is not ClassDeclarationSyntax type)
            return false;
        if (semantics is null)
            return method.ExplicitInterfaceSpecifier is { } specifier
                ? names.Refers(specifier.Name, feature)
                : type.BaseList?.Types.Any(t => names.Refers(t.Type, feature)) == true;

        if (semantics.GetDeclaredSymbol(method) is not { } symbol)
            return false;
        var owner = symbol.ContainingType;
        return owner
            .AllInterfaces.Where(i => i.ToDisplayString() == feature && AppLibrary.Declares(i))
            .SelectMany(i => i.GetMembers(method.Identifier.ValueText))
            .Any(member =>
                SymbolEqualityComparer.Default.Equals(owner.FindImplementationForInterfaceMember(member), symbol)
            );
    }

    public static MethodDeclarationSyntax Append(MethodDeclarationSyntax method, TypeSyntax type, string name)
    {
        var used = method
            .DescendantTokens()
            .Where(t => t.IsKind(SyntaxKind.IdentifierToken))
            .Select(t => t.ValueText)
            .ToHashSet(StringComparer.Ordinal);
        var parameter = name;
        int suffix = 2;
        while (used.Contains(parameter))
            parameter = name + (suffix++).ToString(System.Globalization.CultureInfo.InvariantCulture);
        return method.AddParameterListParameters(
            SyntaxFactory
                .Parameter(SyntaxFactory.Identifier(parameter))
                .WithType(type.WithTrailingTrivia(SyntaxFactory.Space))
                .WithLeadingTrivia(SyntaxFactory.Space)
        );
    }
}
