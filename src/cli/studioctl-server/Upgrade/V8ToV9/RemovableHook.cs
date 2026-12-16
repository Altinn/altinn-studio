using Altinn.Studio.Cli.Upgrade.Forms;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Operations;

namespace Altinn.Studio.Cli.Upgrade.V8ToV9;

/// <summary>A hook that owns its file and has exactly one use, a standalone service registration.</summary>
internal sealed record RemovableHook(
    CSharpSource File,
    INamedTypeSymbol Type,
    IMethodSymbol Method,
    IBlockOperation Body,
    IMethodSymbol? Helper,
    IBlockOperation? HelperBody,
    CSharpSource Services,
    ExpressionStatementSyntax Registration
)
{
    public static IEnumerable<RemovableHook> Find(IReadOnlyList<CSharpSource> files, string contract, string member)
    {
        foreach (var file in files)
        {
            if (
                file.Semantics is not { } model
                || SoleClass(file.Root) is not { } declaration
                || model.GetDeclaredSymbol(declaration)
                    is not {
                        DeclaringSyntaxReferences.Length: 1,
                        BaseType.SpecialType: SpecialType.System_Object,
                        AllInterfaces: [var service]
                    } type
                || !AppLibrary.Declares(service)
                || service.ToDisplayString() != contract
                || !type.GetAttributes().IsEmpty
                || !type.ContainingNamespace.GetMembers().Any(other => !Same(type, other))
                || service.GetMembers(member) is not [IMethodSymbol api]
                || type.FindImplementationForInterfaceMember(api) is not IMethodSymbol method
                || !TryReadMethods(declaration, model, method, out var body, out var helper, out var helperBody)
                || body is null
                || OnlyRegistration(files, type, service, declaration) is not var (services, registration)
            )
                continue;

            yield return new(file, type, method, body, helper, helperBody, services, registration);
        }
    }

    private static ClassDeclarationSyntax? SoleClass(CompilationUnitSyntax root)
    {
        if (
            root.AttributeLists.Count != 0
            || root.Usings.Any(u => u.GlobalKeyword.IsKind(SyntaxKind.GlobalKeyword))
            || root.DescendantTrivia().Any(t => t.IsKind(SyntaxKind.DisabledTextTrivia))
        )
            return null;

        var members = root.Members;
        while (members is [BaseNamespaceDeclarationSyntax ns])
            members = ns.Members;
        return members is [ClassDeclarationSyntax only] ? only : null;
    }

    private static bool TryReadMethods(
        ClassDeclarationSyntax declaration,
        SemanticModel model,
        IMethodSymbol method,
        out IBlockOperation? body,
        out IMethodSymbol? helper,
        out IBlockOperation? helperBody
    )
    {
        body = helperBody = null;
        helper = null;
        foreach (var member in declaration.Members)
        {
            if (member is FieldDeclarationSyntax field && field.Declaration.Variables.All(v => v.Initializer is null))
                continue;
            if (
                member is ConstructorDeclarationSyntax { Initializer: null, Body: { } constructor }
                && model.GetOperation(constructor) is IBlockOperation block
                && block.Operations.All(statement =>
                    statement
                        is IExpressionStatementOperation
                        {
                            Operation: ISimpleAssignmentOperation
                            {
                                Target: IFieldReferenceOperation { Instance: IInstanceReferenceOperation },
                                Value: IParameterReferenceOperation
                            }
                        }
                )
            )
                continue;

            if (
                member is not MethodDeclarationSyntax { Body: { } syntax } other
                || model.GetDeclaredSymbol(other) is not { } symbol
                || model.GetOperation(syntax) is not IBlockOperation operations
                || syntax
                    .DescendantTrivia()
                    .Any(t =>
                        t.IsDirective
                        || t.Kind()
                            is SyntaxKind.SingleLineCommentTrivia
                                or SyntaxKind.MultiLineCommentTrivia
                                or SyntaxKind.SingleLineDocumentationCommentTrivia
                                or SyntaxKind.MultiLineDocumentationCommentTrivia
                    )
            )
                return false;

            if (Same(method, symbol))
                body = operations;
            else if (helper is null)
                (helper, helperBody) = (symbol, operations);
            else
                return false;
        }
        return body is not null;
    }

    // Look at every reference, including aliases, typeof and nameof. A second registration is also a use.
    private static (CSharpSource, ExpressionStatementSyntax)? OnlyRegistration(
        IReadOnlyList<CSharpSource> files,
        INamedTypeSymbol type,
        INamedTypeSymbol service,
        ClassDeclarationSyntax declaration
    )
    {
        (CSharpSource, ExpressionStatementSyntax)? found = null;
        foreach (var file in files)
        {
            if (file.Semantics is not { } model)
                continue;
            foreach (var name in file.Root.DescendantNodes().OfType<SimpleNameSyntax>())
            {
                if (
                    name.Identifier.ValueText != type.Name
                    || (name.SyntaxTree == declaration.SyntaxTree && declaration.Span.Contains(name.Span))
                    || !Same(model.GetSymbolInfo(name).Symbol?.OriginalDefinition, type)
                )
                    continue;
                if (
                    found is not null
                    || name.FirstAncestorOrSelf<ExpressionStatementSyntax>()
                        is not {
                            Parent: BlockSyntax { Parent: BaseMethodDeclarationSyntax or LocalFunctionStatementSyntax },
                            Expression: InvocationExpressionSyntax call
                        } statement
                    || call.Expression.DescendantNodes().OfType<InvocationExpressionSyntax>().Any()
                    || model.GetOperation(call) is not IInvocationOperation invocation
                    || !Registers(invocation, service, type)
                )
                    return null;
                found = (file, statement);
            }
        }
        return found;
    }

    private static bool Registers(IInvocationOperation call, INamedTypeSymbol service, INamedTypeSymbol type)
    {
        var method = call.TargetMethod;
        if (
            method.Name
                is not (
                    "AddTransient"
                    or "AddScoped"
                    or "AddSingleton"
                    or "TryAddTransient"
                    or "TryAddScoped"
                    or "TryAddSingleton"
                )
            || method.ContainingType.ToDisplayString()
                is not (
                    "Microsoft.Extensions.DependencyInjection.ServiceCollectionServiceExtensions"
                    or "Microsoft.Extensions.DependencyInjection.Extensions.ServiceCollectionDescriptorExtensions"
                )
        )
            return false;

        ITypeSymbol? ArgumentType(string name) =>
            (call.Arguments.FirstOrDefault(a => a.Parameter?.Name == name)?.Value as ITypeOfOperation)?.TypeOperand;

        var registered =
            method.TypeArguments.FirstOrDefault() ?? ArgumentType("serviceType") ?? ArgumentType("service");
        if (!Same(registered, service))
            return false;

        if (call.Arguments.FirstOrDefault(a => a.Parameter?.Name == "implementationFactory") is { } factory)
            return Unwrap(factory.Value)
                    is IDelegateCreationOperation
                    {
                        Target: IAnonymousFunctionOperation { Body.Operations: [IReturnOperation returned] }
                    }
                && Same(Unwrap(returned.ReturnedValue)?.Type, type);

        return Same(method.TypeArguments.ElementAtOrDefault(1) ?? ArgumentType("implementationType"), type);
    }

    public static bool Same(ISymbol? left, ISymbol? right) => SymbolEqualityComparer.Default.Equals(left, right);

    public static IOperation? Unwrap(IOperation? value)
    {
        while (value is IConversionOperation { OperatorMethod: null } conversion)
            value = conversion.Operand;
        return value;
    }

    public static bool LibraryMember(ISymbol? member, string owner) =>
        AppLibrary.Declares(member) && member?.ContainingType?.ToDisplayString() == owner;

    public const string DataClient = "Altinn.App.Core.Internal.Data.IDataClient";
    public const string Identifier = "Altinn.App.Core.Models.InstanceIdentifier";

    // Both scenarios select elements from the current instance with d => d.DataType == X.
    public static (IOperation? Instance, IOperation Id)? Selection(IOperation? operation, string method)
    {
        if (
            operation is not IInvocationOperation { Arguments: [var source, var filter] } call
            || call.TargetMethod.Name != method
            || call.TargetMethod.ContainingType.ToDisplayString() != "System.Linq.Enumerable"
            || Unwrap(source.Value) is not IPropertyReferenceOperation { Property.Name: "Data" } data
            || Unwrap(filter.Value)
                is not IDelegateCreationOperation
                {
                    Target: IAnonymousFunctionOperation
                    {
                        Symbol.Parameters: [var parameter],
                        Body.Operations: [IReturnOperation { ReturnedValue: IBinaryOperation comparison }]
                    }
                }
            || comparison.OperatorKind != BinaryOperatorKind.Equals
            || comparison.LeftOperand
                is not IPropertyReferenceOperation
                {
                    Property.Name: "DataType",
                    Instance: IParameterReferenceOperation element
                }
            || !Same(element.Parameter, parameter)
        )
            return null;
        return (data.Instance, comparison.RightOperand);
    }
}
