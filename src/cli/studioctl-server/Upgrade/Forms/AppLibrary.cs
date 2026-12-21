using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Altinn.Studio.Cli.Upgrade.Forms;

/// <summary>What the code of an app uses of the app library.</summary>
internal static class AppLibrary
{
    public static ISymbol? BoundOrFirstCandidate(this SymbolInfo info) =>
        info.Symbol ?? info.CandidateSymbols.FirstOrDefault();

    public static bool Calls(SemanticModel semantics, InvocationExpressionSyntax call, string type, string name) =>
        semantics.GetSymbolInfo(call).Symbol is IMethodSymbol method
        && method.Name == name
        && method.ContainingType.Name == type
        && Declares(method);

    public static bool Implements(IMethodSymbol symbol, string feature, string memberName)
    {
        var owner = symbol.ContainingType;
        return owner
            .AllInterfaces.Where(i => i.ToDisplayString() == feature && Declares(i))
            .SelectMany(i => i.GetMembers(memberName))
            .Any(member =>
                SymbolEqualityComparer.Default.Equals(owner.FindImplementationForInterfaceMember(member), symbol)
            );
    }

    /// <summary>Whether the app library declares a type, method or other symbol.</summary>
    public static bool Declares(ISymbol? symbol) =>
        symbol?.ContainingAssembly?.Name is "Altinn.App.Core" or "Altinn.App.Api";

    /// <summary>
    /// The receiver and the method of a call written <c>receiver.Method(...)</c> or <c>receiver?.Method(...)</c>.
    /// </summary>
    public static (ExpressionSyntax Receiver, SimpleNameSyntax Method)? Call(InvocationExpressionSyntax invocation) =>
        invocation.Expression switch
        {
            MemberAccessExpressionSyntax access => (access.Expression, access.Name),
            MemberBindingExpressionSyntax binding
                when invocation.Parent is ConditionalAccessExpressionSyntax conditional
                    && conditional.WhenNotNull == invocation => (conditional.Expression, binding.Name),
            _ => null,
        };
}

/// <summary>
/// Says whether an expression in a file is of a type of the app library, such as <c>IAppResources</c>. The compiler
/// says when the project is loaded. Otherwise it is the names the file declares with that type, as a field, a
/// property, a parameter or a local, which misses what is declared elsewhere and never takes another type for it.
/// </summary>
internal sealed class ExpressionsOfType
{
    private readonly string _type;
    private readonly SemanticModel? _semantics;
    private readonly HashSet<string> _declared;

    /// <param name="root">The tree the file was opened with.</param>
    /// <param name="semantics">What the names in that tree mean, when the project is loaded.</param>
    /// <param name="type">The name of the type, without its namespace.</param>
    public ExpressionsOfType(CompilationUnitSyntax root, SemanticModel? semantics, string type)
    {
        _type = type;
        _semantics = semantics;
        _declared =
        [
            .. root.DescendantNodes()
                .SelectMany(node =>
                    node switch
                    {
                        VariableDeclarationSyntax variables when Names(variables.Type) => variables.Variables.Select(
                            variable => variable.Identifier.Text
                        ),
                        ParameterSyntax parameter when Names(parameter.Type) => [parameter.Identifier.Text],
                        PropertyDeclarationSyntax property when Names(property.Type) => [property.Identifier.Text],
                        _ => [],
                    }
                ),
        ];
    }

    public bool Has(ExpressionSyntax expression)
    {
        if (_semantics?.GetTypeInfo(expression).Type is { } type)
            return type.Name == _type && AppLibrary.Declares(type);

        return expression switch
        {
            IdentifierNameSyntax name => _declared.Contains(name.Identifier.Text),
            MemberAccessExpressionSyntax { Expression: ThisExpressionSyntax, Name: var member } => _declared.Contains(
                member.Identifier.Text
            ),
            PostfixUnaryExpressionSyntax sure when sure.IsKind(SyntaxKind.SuppressNullableWarningExpression) => Has(
                sure.Operand
            ),
            ParenthesizedExpressionSyntax inner => Has(inner.Expression),
            _ => false,
        };
    }

    // Whether a type is written as the name, with or without a namespace in front and a question mark behind.
    private bool Names(TypeSyntax? written) =>
        written switch
        {
            IdentifierNameSyntax name => name.Identifier.Text == _type,
            QualifiedNameSyntax qualified => qualified.Right.Identifier.Text == _type,
            AliasQualifiedNameSyntax alias => alias.Name.Identifier.Text == _type,
            NullableTypeSyntax nullable => Names(nullable.ElementType),
            _ => false,
        };
}
