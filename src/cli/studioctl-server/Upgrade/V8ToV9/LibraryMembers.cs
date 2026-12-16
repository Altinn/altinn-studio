using Altinn.Studio.Cli.Upgrade.Forms;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Altinn.Studio.Cli.Upgrade.V8ToV9;

/// <summary>Whether a name in the code of an app is a member of the app library, as the compiler says.</summary>
internal static class LibraryMembers
{
    /// <summary>
    /// Whether the name refers to a member of the app library, or declares a method or property of the app that
    /// overrides one or implements one of its interfaces. When the library renames a member, the app's implementation
    /// is renamed with it, and so is a call to the implementation through the app's own type, which the compiler
    /// binds to the app's method.
    /// </summary>
    /// <param name="semantics">What the names mean in the tree the token is in.</param>
    /// <param name="token">An identifier of that tree.</param>
    public static bool Named(SemanticModel semantics, SyntaxToken token)
    {
        var symbol = token.Parent switch
        {
            SimpleNameSyntax name => Bound(semantics.GetSymbolInfo(name)),
            MethodDeclarationSyntax or PropertyDeclarationSyntax => semantics.GetDeclaredSymbol(token.Parent),
            _ => null,
        };
        if (symbol is IMethodSymbol { ReducedFrom: { } extension })
            symbol = extension;
        return symbol is not null
            && (AppLibrary.Declares(symbol) || Overrides(symbol) || Implements(symbol, token.ValueText));
    }

    // A call that does not compile still names the methods it could mean.
    private static ISymbol? Bound(SymbolInfo info) => info.Symbol ?? info.CandidateSymbols.FirstOrDefault();

    private static bool Overrides(ISymbol symbol)
    {
        for (var overridden = Overridden(symbol); overridden is not null; overridden = Overridden(overridden))
        {
            if (AppLibrary.Declares(overridden))
                return true;
        }
        return false;
    }

    private static ISymbol? Overridden(ISymbol symbol) =>
        symbol switch
        {
            IMethodSymbol method => method.OverriddenMethod,
            IPropertySymbol property => property.OverriddenProperty,
            _ => null,
        };

    // By the name as written, since an explicit implementation has the interface in its name.
    // Only interfaces named in the type's own base list (directly, or through another interface it names) map to
    // members declared on this type: a class that only inherits an interface from a base class keeps its base class's
    // implementation, so a hiding `new` method or an override of an external base class does not implement it here.
    private static bool Implements(ISymbol symbol, string name) =>
        symbol.ContainingType is { } type
        && OwnInterfaces(type)
            .Any(contract =>
                AppLibrary.Declares(contract)
                && contract
                    .GetMembers(name)
                    .Any(member =>
                        SymbolEqualityComparer.Default.Equals(type.FindImplementationForInterfaceMember(member), symbol)
                        || ImplementsWithAddedGlobalUsings(symbol, member)
                    )
            );

    private static IEnumerable<INamedTypeSymbol> OwnInterfaces(INamedTypeSymbol type)
    {
        var seen = new HashSet<INamedTypeSymbol>(SymbolEqualityComparer.Default);
        foreach (var direct in type.Interfaces)
        {
            if (seen.Add(direct))
                yield return direct;
            foreach (var inherited in direct.AllInterfaces)
            {
                if (seen.Add(inherited))
                    yield return inherited;
            }
        }
    }

    // An earlier migration may have added a parameter whose type relies on a namespace the upgrade adds as a global
    // using, which the v8 project does not yet import. That parameter binds as an error type here, so Roslyn cannot match
    // the method to the interface member even though it implements it once the upgrade's global usings are in place.
    private static bool ImplementsWithAddedGlobalUsings(ISymbol symbol, ISymbol member)
    {
        if (
            symbol is not IMethodSymbol { IsStatic: false, IsOverride: false } method
            || member is not IMethodSymbol contract
            || method.Parameters.Length != contract.Parameters.Length
            || !method.Parameters.Any(parameter => parameter.Type.TypeKind == TypeKind.Error)
        )
            return false;

        bool matchesName =
            method.MethodKind == MethodKind.ExplicitInterfaceImplementation
                ? method.Name == $"{contract.ContainingType.ToDisplayString()}.{contract.Name}"
                : method.DeclaredAccessibility == Accessibility.Public && method.Name == contract.Name;
        if (!matchesName)
            return false;

        for (int i = 0; i < method.Parameters.Length; i++)
        {
            var actual = method.Parameters[i].Type;
            var expected = contract.Parameters[i].Type;
            if (SymbolEqualityComparer.Default.Equals(actual, expected))
                continue;
            if (
                actual.TypeKind == TypeKind.Error
                && actual.Name == expected.Name
                && expected.ContainingNamespace is { } @namespace
                && TypeNames.AtHandAfterTheUpgrade.Contains(@namespace.ToDisplayString())
            )
                continue;
            return false;
        }
        return true;
    }
}
