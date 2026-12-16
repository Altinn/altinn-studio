using Altinn.Studio.Cli.UpgradeV2.Forms;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Altinn.Studio.Cli.UpgradeV2.V8ToV9.RuleFunctions;

/// <summary>
/// Registers generated data processors in <c>App/Program.cs</c>'s <c>RegisterCustomAppServices</c> so they run before
/// the app's own data processors. Uses <see cref="TypeNames.Written"/> with semantics when available so added type
/// names stay unambiguous.
/// </summary>
internal sealed class ProgramRegistrationUpdater
{
    private const string DataProcessorFullName = "Altinn.App.Core.Features.IDataProcessor";
    private const string DataWriteProcessorFullName = "Altinn.App.Core.Features.IDataWriteProcessor";

    private readonly CSharpFile? _program;
    private readonly CSharpNames _appNames;
    private readonly string _dataProcessorType;
    private readonly string _dataWriteProcessorType;
    private readonly BlockSyntax? _originalBody;
    private readonly List<string> _registered = [];
    private CompilationUnitSyntax? _updated;
    private bool _usesShortGeneratedName;

    public ProgramRegistrationUpdater(CSharpFile? program, CSharpNames allNames, CSharpNames appNames)
    {
        _program = program;
        _appNames = appNames;
        _originalBody = program is not null ? FindRegistrationBody(program.Root) : null;
        if (program is not null && _originalBody is not null)
        {
            _dataProcessorType = TypeNames
                .Written(DataProcessorFullName, _originalBody, program.Semantics, allNames)
                .ToString();
            _dataWriteProcessorType = TypeNames
                .Written(DataWriteProcessorFullName, _originalBody, program.Semantics, allNames)
                .ToString();
        }
        else
        {
            _dataProcessorType = "IDataProcessor";
            _dataWriteProcessorType = "IDataWriteProcessor";
        }
    }

    public bool TryRegister(string className)
    {
        if (_program is null || _originalBody is null)
            return false;

        var writtenClass = WrittenGeneratedClass(className, _originalBody, _program.Semantics, _appNames);
        var rewriter = new Rewriter(className, writtenClass, _dataProcessorType, _dataWriteProcessorType);
        if (rewriter.Visit(_updated ?? _program.Root) is not CompilationUnitSyntax next || !rewriter.RegistrationAdded)
            return false;

        _registered.Add(className);
        if (writtenClass == className)
            _usesShortGeneratedName = true;
        _updated = next;
        return true;
    }

    /// <summary>Applies all accumulated registrations to <c>App/Program.cs</c> when anything changed.</summary>
    public IReadOnlyList<string> Apply()
    {
        if (_program is null || _updated is null || _registered.Count == 0)
            return [];

        var finalRoot = _usesShortGeneratedName ? AddNamespace(_updated) : _updated;
        if (finalRoot.ToFullString() == _program.Root.ToFullString())
            return [];

        _program.Replace(finalRoot);
        return _registered;
    }

    private static string WrittenGeneratedClass(
        string className,
        SyntaxNode at,
        SemanticModel? semantics,
        CSharpNames names
    )
    {
        var fullName = DataProcessorGenerator.GeneratedNamespace + "." + className;
        var conflictingSemantic = semantics?.LookupNamespacesAndTypes(at.SpanStart, name: className) switch
        {
            [INamedTypeSymbol type] => type.ToDisplayString() != fullName,
            null or [] => false,
            _ => true,
        };
        return conflictingSemantic || names.Declares(className) ? "global::" + fullName : className;
    }

    private static BlockSyntax? FindRegistrationBody(CompilationUnitSyntax root) =>
        root.DescendantNodes()
            .OfType<MethodDeclarationSyntax>()
            .FirstOrDefault(m => m.Identifier.ValueText == "RegisterCustomAppServices" && m.Body is not null)
            ?.Body
        ?? root.DescendantNodes()
            .OfType<LocalFunctionStatementSyntax>()
            .FirstOrDefault(f => f.Identifier.ValueText == "RegisterCustomAppServices" && f.Body is not null)
            ?.Body;

    private static CompilationUnitSyntax AddNamespace(CompilationUnitSyntax root)
    {
        if (root.Usings.Any(directive => directive.Name?.ToString() == DataProcessorGenerator.GeneratedNamespace))
            return root;

        var directive = SyntaxFactory
            .UsingDirective(SyntaxFactory.ParseName(DataProcessorGenerator.GeneratedNamespace))
            .WithUsingKeyword(SyntaxFactory.Token(SyntaxKind.UsingKeyword).WithTrailingTrivia(SyntaxFactory.Space));
        if (root.Usings.Count == 0)
            return root.AddUsings(directive.WithTrailingTrivia(SyntaxFactory.LineFeed));

        var last = root.Usings[^1];
        return root.AddUsings(
            directive.WithLeadingTrivia(last.GetLeadingTrivia()).WithTrailingTrivia(last.GetTrailingTrivia())
        );
    }

    private sealed class Rewriter(
        string className,
        string writtenClassName,
        string dataProcessorType,
        string dataWriteProcessorType
    ) : CSharpSyntaxRewriter
    {
        public bool RegistrationAdded { get; private set; }

        public override SyntaxNode? VisitMethodDeclaration(MethodDeclarationSyntax node)
        {
            if (node.Identifier.ValueText == "RegisterCustomAppServices" && node.Body is not null)
                return ProcessFunctionBody(node, node.Body, (n, b) => n.WithBody(b));
            return base.VisitMethodDeclaration(node);
        }

        public override SyntaxNode? VisitLocalFunctionStatement(LocalFunctionStatementSyntax node)
        {
            if (node.Identifier.ValueText == "RegisterCustomAppServices" && node.Body is not null)
                return ProcessFunctionBody(node, node.Body, (n, b) => n.WithBody(b));
            return base.VisitLocalFunctionStatement(node);
        }

        private T ProcessFunctionBody<T>(T node, BlockSyntax body, Func<T, BlockSyntax, T> withBody)
            where T : SyntaxNode
        {
            var statements = body.Statements;
            var insertions = SyntaxFactory.List<StatementSyntax>();
            if (
                statements is [TryStatementSyntax { Catches.Count: 0, Finally: { Block: var final } } guarded]
                && final.Statements.All(IsProcessorInsertion)
            )
            {
                statements = guarded.Block.Statements;
                insertions = final.Statements;
            }
            var update = CreateRegistrationStatement(0, dataProcessorType, writtenClassName);
            var create = CreateRegistrationStatement(1, dataWriteProcessorType, writtenClassName);
            if (
                !statements.Any(statement => !ReferenceEquals(statement, RemoveGeneratedRegistrations(statement)))
                && insertions.Count(IsGeneratedRegistration) == 2
                && insertions[^2].IsEquivalentTo(update)
                && insertions[^1].IsEquivalentTo(create)
            )
            {
                RegistrationAdded = true;
                return node;
            }

            statements = SyntaxFactory.List(statements.Select(RemoveGeneratedRegistrations).OfType<StatementSyntax>());
            insertions = SyntaxFactory.List(insertions.Select(RemoveGeneratedRegistrations).OfType<StatementSyntax>());
            // Let app registrations, including TryAdd calls in helpers, run before adding our descriptors.
            // Finally also covers an early return from the app's registration method.
            var wrapper = SyntaxFactory.TryStatement(
                SyntaxFactory.Block(statements),
                default,
                SyntaxFactory.FinallyClause(SyntaxFactory.Block(insertions.Add(update).Add(create)))
            );
            RegistrationAdded = true;
            return withBody(
                node,
                body.WithStatements(SyntaxFactory.SingletonList<StatementSyntax>(wrapper))
                    .NormalizeWhitespace()
                    .WithTriviaFrom(body)
            );
        }

        private StatementSyntax? RemoveGeneratedRegistrations(StatementSyntax statement)
        {
            if (statement is not ExpressionStatementSyntax expressionStatement)
                return statement;
            var expression = RemoveGeneratedRegistrations(expressionStatement.Expression);
            if (ReferenceEquals(expression, expressionStatement.Expression))
                return statement;
            // Keep app registrations and other calls in the receiver chain as executable statements.
            return expression is InvocationExpressionSyntax ? expressionStatement.WithExpression(expression) : null;
        }

        private ExpressionSyntax RemoveGeneratedRegistrations(ExpressionSyntax expression)
        {
            if (
                expression
                is not InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax member } invocation
            )
                return expression;
            var receiver = RemoveGeneratedRegistrations(member.Expression);
            if (IsGeneratedRegistration(SyntaxFactory.ExpressionStatement(invocation)))
                return receiver;
            return ReferenceEquals(receiver, member.Expression)
                ? expression
                : invocation.WithExpression(member.WithExpression(receiver));
        }

        private static bool IsProcessorInsertion(StatementSyntax statement) =>
            RegistrationTypes(statement) is { Count: 2 } types
            && TypeName(types[0]) is "IDataProcessor" or "IDataWriteProcessor"
            && statement
                is ExpressionStatementSyntax
                {
                    Expression: InvocationExpressionSyntax
                    {
                        Expression: MemberAccessExpressionSyntax { Name.Identifier.ValueText: "Insert" },
                    },
                };

        private bool IsGeneratedRegistration(StatementSyntax statement) =>
            RegistrationTypes(statement) is { Count: 2 } types
            && TypeName(types[0]) is "IDataProcessor" or "IDataWriteProcessor"
            && IsGeneratedClass(types[1]);

        private bool IsGeneratedClass(TypeSyntax type) =>
            type.ToString() == className
            || type.ToString() == $"{DataProcessorGenerator.GeneratedNamespace}.{className}"
            || type.ToString() == $"global::{DataProcessorGenerator.GeneratedNamespace}.{className}";

        private static SeparatedSyntaxList<TypeSyntax>? RegistrationTypes(StatementSyntax statement)
        {
            if (statement is not ExpressionStatementSyntax { Expression: InvocationExpressionSyntax invocation })
                return null;
            if (
                invocation.Expression is MemberAccessExpressionSyntax { Name.Identifier.ValueText: "Insert" }
                && invocation.ArgumentList.Arguments is [_, { Expression: InvocationExpressionSyntax descriptor }]
                && descriptor.Expression
                    is MemberAccessExpressionSyntax
                    {
                        Expression: var factory,
                        Name: GenericNameSyntax
                        {
                            Identifier.ValueText: "Transient",
                            TypeArgumentList.Arguments: var inserted,
                        },
                    }
                && factory.ToString() == "global::Microsoft.Extensions.DependencyInjection.ServiceDescriptor"
            )
                return inserted;
            return
                invocation.Expression
                    is MemberAccessExpressionSyntax
                    {
                        Name: GenericNameSyntax
                        {
                            Identifier.ValueText: "AddTransient" or "AddScoped" or "AddSingleton",
                            TypeArgumentList.Arguments: var types,
                        },
                    }
                ? types
                : null;
        }

        private static string TypeName(TypeSyntax type) =>
            type switch
            {
                QualifiedNameSyntax qualified => qualified.Right.Identifier.ValueText,
                AliasQualifiedNameSyntax alias => alias.Name.Identifier.ValueText,
                IdentifierNameSyntax identifier => identifier.Identifier.ValueText,
                _ => type.ToString(),
            };

        private static ExpressionStatementSyntax CreateRegistrationStatement(
            int index,
            string interfaceName,
            string classNameText
        )
        {
            var statement = SyntaxFactory.ParseStatement(
                $"services.Insert({index}, global::Microsoft.Extensions.DependencyInjection.ServiceDescriptor.Transient<{interfaceName}, {classNameText}>());"
            );

            if (statement is ExpressionStatementSyntax expressionStatement)
                return expressionStatement.WithLeadingTrivia().WithTrailingTrivia();

            throw new InvalidOperationException($"Failed to create registration statement for {classNameText}");
        }
    }
}
