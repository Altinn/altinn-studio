using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Altinn.Studio.Cli.UpgradeV2.V8ToV9;

/// <summary>How to write the name of a type where code is added, so that the name means that type there.</summary>
internal static class TypeNames
{
    /// <summary>
    /// The type by its name alone where that name means it, and otherwise by its full name from <c>global::</c>. The
    /// compiler says what the name means when the project is loaded. Without it, the name means the type where the
    /// code imports its namespace and the app declares no type of that name.
    /// </summary>
    /// <param name="fullName">The full name of the type, which has no type parameters and means the same in v8 and v9.</param>
    /// <param name="at">A node of the tree the file was opened with, where the name is written.</param>
    /// <param name="semantics">What the names in that tree mean, when the project is loaded.</param>
    /// <param name="names">The names of the code of the app.</param>
    public static TypeSyntax Written(string fullName, SyntaxNode at, SemanticModel? semantics, CSharpNames names)
    {
        int dot = fullName.LastIndexOf('.');
        string simple = fullName[(dot + 1)..];
        bool alone = semantics is not null
            ? semantics.LookupNamespacesAndTypes(at.SpanStart, name: simple) is [INamedTypeSymbol type]
                && type.ToDisplayString() == fullName
            : names.Imports(at, fullName[..dot]) && !names.Declares(simple);
        return alone ? SyntaxFactory.IdentifierName(simple) : SyntaxFactory.ParseName("global::" + fullName);
    }
}
