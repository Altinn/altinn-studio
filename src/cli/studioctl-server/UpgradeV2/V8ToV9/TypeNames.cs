using Altinn.Studio.Cli.UpgradeV2.Forms;
using Microsoft.CodeAnalysis;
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

    public static TypeSyntax Written(string fullName, SyntaxNode at, SemanticModel? semantics, CSharpNames names) =>
        TypeName.Written(fullName, at, semantics, names, AtHandAfterTheUpgrade);
}
