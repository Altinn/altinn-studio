using Altinn.Studio.Cli.UpgradeV2.Forms;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Altinn.Studio.Cli.UpgradeV2.V8ToV9;

/// <summary>
/// Whether a call is of the builder of a Correspondence request of the app library. The compiler says when the project
/// is loaded. Otherwise it is a call in a chain that starts at a builder type of the library, or at a name declared as
/// one or given one.
/// </summary>
internal static class CorrespondenceBuilders
{
    public const string Namespace = "Altinn.App.Core.Features.Correspondence.Builder";

    // How far a local is followed to what it was given, should code give a name itself.
    private const int Depth = 4;

    /// <param name="call">A call of the tree the semantics are of.</param>
    /// <param name="receiver">What the method is called on.</param>
    /// <param name="semantics">What the names in the tree mean, when the project is loaded.</param>
    /// <param name="names">The names of the code of the app.</param>
    public static bool IsCall(
        InvocationExpressionSyntax call,
        ExpressionSyntax receiver,
        SemanticModel? semantics,
        CSharpNames names
    )
    {
        if (semantics is not null)
        {
            var info = semantics.GetSymbolInfo(call);
            if ((info.Symbol ?? info.CandidateSymbols.FirstOrDefault()) is IMethodSymbol method)
                return AppLibrary.Declares(method)
                    && method.ContainingType.ContainingNamespace?.ToDisplayString() == Namespace;
        }
        return Starts(receiver, names);
    }

    /// <summary>Whether a chain of calls starts at a builder of the library, as far as the code of the app tells.</summary>
    public static bool Starts(ExpressionSyntax receiver, CSharpNames names) => Starts(receiver, names, depth: 0);

    /// <summary>The types a name is declared with where it is used. A declaration without a type gives null.</summary>
    public static List<TypeSyntax?> Declared(ExpressionSyntax name) =>
        name switch
        {
            IdentifierNameSyntax identifier => CSharpNames.Declarations(
                identifier,
                identifier.Identifier.Text,
                inMember: true
            ),
            MemberAccessExpressionSyntax { Expression: ThisExpressionSyntax, Name: var member } =>
                CSharpNames.Declarations(member, member.Identifier.Text, inMember: false),
            _ => [],
        };

    /// <summary>What the locals of the name that are declared with var are given, in the member the name is used in.</summary>
    public static List<ExpressionSyntax> Initializers(ExpressionSyntax name) =>
        name is IdentifierNameSyntax identifier
        && name.Ancestors().OfType<MemberDeclarationSyntax>().FirstOrDefault() is { } member
            ?
            [
                .. member
                    .DescendantNodes()
                    .OfType<VariableDeclaratorSyntax>()
                    .Where(variable =>
                        variable.Identifier.Text == identifier.Identifier.Text
                        && variable.Parent is VariableDeclarationSyntax { Type.IsVar: true }
                    )
                    .Select(variable => variable.Initializer?.Value)
                    .OfType<ExpressionSyntax>(),
            ]
            : [];

    private static bool Starts(ExpressionSyntax receiver, CSharpNames names, int depth)
    {
        var start = receiver;
        while (true)
        {
            if (start is InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax access })
                start = access.Expression;
            else if (start is ParenthesizedExpressionSyntax parenthesized)
                start = parenthesized.Expression;
            else
                break;
        }
        if (Simple(start) is not { } name)
            return false;
        if (name.EndsWith("Builder", StringComparison.Ordinal) && names.Refers(start, $"{Namespace}.{name}"))
            return true;
        if (depth >= Depth)
            return false;
        var declared = Declared(start);
        var given = Initializers(start);
        return declared.Count > 0
            && declared.All(type =>
                type is null
                    ? given.Count > 0
                    : Simple(type) is { } typeName && names.Refers(type, $"{Namespace}.{typeName}")
            )
            && given.All(value => Starts(value, names, depth + 1));
    }

    private static string? Simple(SyntaxNode node) =>
        node switch
        {
            IdentifierNameSyntax identifier => identifier.Identifier.Text,
            GenericNameSyntax generic => generic.Identifier.Text,
            QualifiedNameSyntax qualified => qualified.Right.Identifier.Text,
            AliasQualifiedNameSyntax alias => alias.Name.Identifier.Text,
            MemberAccessExpressionSyntax access => access.Name.Identifier.Text,
            NullableTypeSyntax nullable => Simple(nullable.ElementType),
            _ => null,
        };
}
