using Altinn.Studio.Cli.UpgradeV2.Forms;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Altinn.Studio.Cli.UpgradeV2.V8ToV9;

/// <summary>How to write the name of a type where code is added, so that the name means that type there.</summary>
internal static class TypeNames
{
    // The namespaces every file of the app has at hand once the upgrade has run. The upgrade turns on implicit
    // usings, with which the SDK imports the first seven everywhere, and adds the last as a global using. So a type of
    // one of them is written as a person would write it, by its name alone, also in a file that does not import it.
    internal static readonly IReadOnlySet<string> AtHandAfterTheUpgrade = new HashSet<string>(StringComparer.Ordinal)
    {
        "System",
        "System.Collections.Generic",
        "System.IO",
        "System.Linq",
        "System.Net.Http",
        "System.Threading",
        "System.Threading.Tasks",
        "Altinn.App.Core.Features",
    };

    /// <summary>
    /// The type by its name alone where that name means it, and otherwise by its full name from <c>global::</c>.
    /// <para>
    /// The name alone means the type where the code has its namespace at hand and nothing else there has that name:
    /// no type the app declares, no member, local or parameter in scope, and with the project loaded, nothing else the
    /// compiler finds by it.
    /// </para>
    /// </summary>
    /// <param name="fullName">The full name of the type, which has no type parameters and means the same in v8 and v9.</param>
    /// <param name="at">A node of the tree the file was opened with, where the name is written.</param>
    /// <param name="semantics">What the names in that tree mean, when the project is loaded.</param>
    /// <param name="names">The names of the code of the app.</param>
    public static TypeSyntax Written(string fullName, SyntaxNode at, SemanticModel? semantics, CSharpNames names)
    {
        int dot = fullName.LastIndexOf('.');
        string @namespace = fullName[..dot];
        string simple = fullName[(dot + 1)..];
        bool atHand = AtHandAfterTheUpgrade.Contains(@namespace) || names.Imports(at, @namespace);
        bool alone = semantics?.LookupSymbols(at.SpanStart, name: simple) switch
        {
            // The compiler finds one type by the name, and no member, local or parameter shadows it.
            [INamedTypeSymbol type] => type.ToDisplayString() == fullName,
            // It finds none in the app before the upgrade. The upgrade brings the namespace.
            [] => atHand && !names.Declares(simple) && !names.AliasesOther(at, simple, fullName),
            // Without the project, check the app's types, using aliases and any member, local or parameter in scope.
            null => atHand
                && !names.Declares(simple)
                && !names.AliasesOther(at, simple, fullName)
                && CSharpNames.Declarations(at, simple, inMember: true).Count == 0,
            _ => false,
        };
        return alone ? SyntaxFactory.IdentifierName(simple) : SyntaxFactory.ParseName("global::" + fullName);
    }
}
