using Altinn.Studio.Cli.Upgrade.Forms;
using Microsoft.CodeAnalysis;

namespace Altinn.Studio.Cli.Upgrade.V8ToV9;

/// <summary>How to write the name of a type where code is added, so that the name means that type there.</summary>
internal static class TypeNames
{
    // An app project uses the Web SDK, which Altinn.App.Api needs, and the upgrade turns on its implicit usings.
    internal static readonly IReadOnlySet<string> AtHandAfterTheUpgrade = new HashSet<string>(
        ProjectGlobalUsings.Sdk.Concat(ProjectGlobalUsings.WebSdk),
        StringComparer.Ordinal
    )
    {
        ImplicitUsings.FeaturesNamespace,
    };

    public static WrittenType Written(string fullName, SyntaxNode at, SemanticModel? semantics, CSharpNames names) =>
        TypeName.Written(fullName, at, semantics, names, AtHandAfterTheUpgrade);

    public static WrittenType OfTheNewLibrary(string fullName, SyntaxNode at, CSharpNames names) =>
        TypeName.OfTheNewLibrary(fullName, at, names, AtHandAfterTheUpgrade);
}
