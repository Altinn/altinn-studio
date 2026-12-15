using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Altinn.Studio.Cli.UpgradeV2.V8ToV9;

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
    private static bool Implements(ISymbol symbol, string name) =>
        symbol.ContainingType is { } type
        && type.AllInterfaces.Any(contract =>
            AppLibrary.Declares(contract)
            && contract
                .GetMembers(name)
                .Any(member =>
                    SymbolEqualityComparer.Default.Equals(type.FindImplementationForInterfaceMember(member), symbol)
                )
        );
}
