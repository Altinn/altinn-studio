using Altinn.Studio.Cli.Upgrade.Forms;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Altinn.Studio.Cli.Upgrade.V8ToV9;

/// <summary>How to write the name of a type where code is added, so that the name means that type there.</summary>
internal static class TypeNames
{
    internal static readonly IReadOnlySet<string> AtHandAfterTheUpgrade = new HashSet<string>(
        ProjectGlobalUsings.Sdk,
        StringComparer.Ordinal
    )
    {
        ImplicitUsings.FeaturesNamespace,
    };

    public static TypeSyntax Written(string fullName, SyntaxNode at, SemanticModel? semantics, CSharpNames names) =>
        TypeName.Written(fullName, at, semantics, names, AtHandAfterTheUpgrade);
}
