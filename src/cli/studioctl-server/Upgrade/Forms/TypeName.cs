using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Altinn.Studio.Cli.Upgrade.Forms;

/// <summary>A type's name as written where code is added, and the namespace the file must import for it.</summary>
/// <param name="Name">The name.</param>
/// <param name="Import">
/// The namespace to add a using directive for with <see cref="UsingDirectives.Add"/>, when the code is kept, or
/// <c>null</c> when the name means the type without one.
/// </param>
internal readonly record struct WrittenType(TypeSyntax Name, string? Import);

/// <summary>How to write the name of a type where code is added, so that the name means that type there.</summary>
internal static class TypeName
{
    /// <summary>
    /// The type by its name alone, with a using directive for its namespace when the code does not have it at hand.
    /// <para>
    /// The name alone means the type when no type the app declares has it, no member, local or parameter in scope has
    /// it, no using alias names something else by it, and with the project loaded, the compiler finds nothing else by
    /// it and the using makes no other name in the file ambiguous. Only where it cannot is the type written from
    /// <c>global::</c>.
    /// </para>
    /// </summary>
    /// <param name="fullName">The full name of the type, which has no type parameters.</param>
    /// <param name="at">A node of the tree the file was opened with, where the name is written.</param>
    /// <param name="semantics">What the names in that tree mean, when the project is loaded.</param>
    /// <param name="names">The names of the code of the app.</param>
    /// <param name="atHand">Namespaces the upgrade brings into scope in every file.</param>
    public static WrittenType Written(
        string fullName,
        SyntaxNode at,
        SemanticModel? semantics,
        CSharpNames names,
        IEnumerable<string> atHand
    )
    {
        int dot = fullName.LastIndexOf('.');
        string @namespace = fullName[..dot];
        string simple = fullName[(dot + 1)..];
        bool imported = atHand.Contains(@namespace, StringComparer.Ordinal) || names.Imports(at, @namespace);
        bool free = !names.Declares(simple) && !names.AliasesOther(at, simple, fullName);
        var found = semantics?.LookupSymbols(at.SpanStart, name: simple);
        bool alone = (semantics, found) switch
        {
            // The compiler finds one type by the name, and no member, local or parameter shadows it.
            (_, [INamedTypeSymbol type]) => type.ToDisplayString() == fullName,
            // It finds none in the app before the upgrade.
            ({ } model, []) => free && (imported || !Ambiguates(model, @namespace)),
            // Without the project, check the app's types, using aliases and any member, local or parameter in scope.
            (null, _) => free && CSharpNames.Declarations(at, simple, inMember: true).Count == 0,
            _ => false,
        };
        if (!alone)
            return new WrittenType(SyntaxFactory.ParseName("global::" + fullName), null);
        bool needsImport = !imported && found is not [INamedTypeSymbol];
        return new WrittenType(SyntaxFactory.IdentifierName(simple), needsImport ? @namespace : null);
    }

    // Whether a using directive for the namespace at the top of the file would make a type name the file writes
    // ambiguous: one it finds through another using directive, which the namespace also has a type of.
    private static bool Ambiguates(SemanticModel semantics, string @namespace)
    {
        INamespaceSymbol? imported = semantics.Compilation.GlobalNamespace;
        foreach (var part in @namespace.Split('.'))
            imported = imported?.GetNamespaceMembers().FirstOrDefault(member => member.Name == part);
        if (imported is null)
            return false;
        var types = imported
            .GetTypeMembers()
            .Where(type => type.DeclaredAccessibility == Accessibility.Public)
            .Select(type => (type.Name, type.Arity))
            .ToHashSet();
        var simpleNames = types.Select(type => type.Name).ToHashSet(StringComparer.Ordinal);
        var root = semantics.SyntaxTree.GetRoot();
        foreach (var name in root.DescendantNodes().OfType<SimpleNameSyntax>())
        {
            string text = name.Identifier.ValueText;
            if (!simpleNames.Contains(text) && !simpleNames.Contains(text + "Attribute"))
                continue;
            if (
                name.Parent is QualifiedNameSyntax qualified && qualified.Right == name
                || name.Parent is MemberAccessExpressionSyntax access && access.Name == name
                || name.Parent is AliasQualifiedNameSyntax
                || semantics.GetAliasInfo(name) is not null
            )
                continue;
            var type = semantics.GetSymbolInfo(name).Symbol switch
            {
                INamedTypeSymbol named => named,
                IMethodSymbol { MethodKind: MethodKind.Constructor } constructor when name.Parent is AttributeSyntax =>
                    constructor.ContainingType,
                _ => null,
            };
            if (
                type is null
                || type.ContainingType is not null
                || type.ContainingNamespace.ToDisplayString() == @namespace
                || Encloses(semantics, name, type.ContainingNamespace)
            )
                continue;
            if (types.Contains((type.Name, type.Arity)))
                return true;
        }
        return false;
    }

    // A type of a namespace the code is in is found before the types of the namespaces it imports.
    private static bool Encloses(SemanticModel semantics, SyntaxNode at, INamespaceSymbol @namespace)
    {
        if (@namespace.IsGlobalNamespace)
            return true;
        string name = @namespace.ToDisplayString();
        var symbol = semantics.GetEnclosingSymbol(at.SpanStart);
        for (var current = symbol as INamespaceSymbol ?? symbol?.ContainingNamespace; current is not null; )
        {
            if (current.ToDisplayString() == name)
                return true;
            current = current.ContainingNamespace;
        }
        return false;
    }
}
