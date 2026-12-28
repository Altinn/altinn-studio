using Altinn.Studio.Cli.Upgrade.Forms;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Operations;

namespace Altinn.Studio.Cli.Upgrade.V8ToV9.Hooks;

internal sealed record Storage(IInvocationOperation Operation, InvocationExpressionSyntax Node, string Client)
{
    public string Name => Operation.TargetMethod.Name;
    public string Member => Client + "." + Name;
    public bool FormWrite => Name is "UpdateData" or "UpdateFormData";
    public bool Lock => Name is "LockDataElement" or "UnlockDataElement";
    public bool Delete => Name is "DeleteData" or "DeleteBinaryData";
    public bool Add => Name is "InsertFormData" or "InsertBinaryData" or "GenerateAndStorePdf";
    public bool Values => Name is "UpdateDataValue" or "UpdateDataValues";
    public bool Writes =>
        FormWrite
        || Lock
        || Delete
        || Values
        || Name
            is "InsertFormData"
                or "InsertBinaryData"
                or "UpdateBinaryData"
                or "Update"
                or "UpdateProcess"
                or "UpdateProcessAndEvents"
                or "CreateInstance"
                or "AddCompleteConfirmation"
                or "UpdateSubstatus"
                or "UpdatePresentationTexts"
                or "DeleteInstance"
                or "InsertJsonObject"
                or "UpdateJsonObject"
                or "DeleteById";

    public static string? ClientOf(ITypeSymbol type)
    {
        foreach (var item in type.AllInterfaces.Cast<ITypeSymbol>().Prepend(type))
            if (
                AppLibrary.Declares(item)
                && item.OriginalDefinition.ToDisplayString()
                    is RemovableHook.DataClient
                        or "Altinn.App.Core.Internal.Instances.IInstanceClient"
                        or "Altinn.App.Core.Internal.Data.IDataService"
                        or "Altinn.App.Core.Internal.Pdf.IPdfService"
            )
                return item.Name;
        return null;
    }

    public static Storage? Read(IInvocationOperation operation)
    {
        var method = operation.TargetMethod.ReducedFrom ?? operation.TargetMethod;
        if (!AppLibrary.Declares(method) || operation.Syntax is not InvocationExpressionSyntax invocation)
            return null;
        var type = method.IsExtensionMethod ? method.Parameters[0].Type : method.ContainingType;
        return ClientOf(type) is { } name ? new(operation, invocation, name) : null;
    }

    private IArgumentOperation? Written(string[] names) =>
        Operation.Arguments.FirstOrDefault(a =>
            a.ArgumentKind != ArgumentKind.DefaultValue && a.Parameter != null && names.Contains(a.Parameter.Name)
        );

    public IOperation? Value(params string[] names) => Written(names)?.Value;

    // Roslyn may bind an argument to just the operand inside a null-forgiving expression.
    public ExpressionSyntax? Arg(params string[] names)
    {
        var node = Written(names)?.Syntax;
        return node?.AncestorsAndSelf()
                .TakeWhile(n => n is not InvocationExpressionSyntax)
                .OfType<ArgumentSyntax>()
                .FirstOrDefault()
                ?.Expression
            ?? node as ExpressionSyntax;
    }

    public ExpressionSyntax Task =>
        Node.Parent
            is MemberAccessExpressionSyntax
            {
                Name.Identifier.ValueText: "ConfigureAwait",
                Parent: InvocationExpressionSyntax configured
            }
            ? configured
            : Node;
    public ExpressionSyntax Result =>
        Task.Parent switch
        {
            AwaitExpressionSyntax awaited => awaited,
            MemberAccessExpressionSyntax { Name.Identifier.ValueText: "Result" } result => result,
            MemberAccessExpressionSyntax
            {
                Name.Identifier.ValueText: "GetAwaiter",
                Parent: InvocationExpressionSyntax
                {
                    Parent: MemberAccessExpressionSyntax
                    {
                        Name.Identifier.ValueText: "GetResult",
                        Parent: InvocationExpressionSyntax blocked
                    }
                }
            } => blocked,
            _ => Task,
        };
    public StatementSyntax? Statement => Result.FirstAncestorOrSelf<StatementSyntax>();
    public ISymbol? Target =>
        Result.Parent switch
        {
            EqualsValueClauseSyntax
            {
                Parent: VariableDeclaratorSyntax
                {
                    Parent: VariableDeclarationSyntax { Variables.Count: 1, Parent: LocalDeclarationStatementSyntax }
                } variable
            } => Operation.SemanticModel?.GetDeclaredSymbol(variable),
            AssignmentExpressionSyntax { Parent: ExpressionStatementSyntax } assignment
                when assignment.IsKind(SyntaxKind.SimpleAssignmentExpression) => Operation
                .SemanticModel?.GetSymbolInfo(assignment.Left)
                .Symbol,
            _ => null,
        };
    public bool Discarded =>
        Result.Parent is ExpressionStatementSyntax
        || Result.Parent is AssignmentExpressionSyntax { Parent: ExpressionStatementSyntax } a
            && Operation.SemanticModel?.GetOperation(a.Left) is IDiscardOperation;
    public bool Nested =>
        Node.Ancestors().Any(n => n is AnonymousFunctionExpressionSyntax or LocalFunctionStatementSyntax);
    public bool Unused =>
        Result != Task
        && Result.Parent is EqualsValueClauseSyntax
        && Statement is LocalDeclarationStatementSyntax local
        && local.UsingKeyword.IsKind(SyntaxKind.None)
        && Target is ILocalSymbol variable
        && local.Parent is { } parent
        && !parent
            .DescendantNodes()
            .OfType<IdentifierNameSyntax>()
            .Any(n =>
                n.Identifier.ValueText == variable.Name
                && RemovableHook.Same(Operation.SemanticModel?.GetSymbolInfo(n).Symbol, variable)
            );
}
