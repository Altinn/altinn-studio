using Altinn.Studio.Cli.Upgrade.Forms;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Altinn.Studio.Cli.Upgrade.V8ToV9.RuleFunctions;

/// <summary>
/// Registers generated data processors in <c>App/Program.cs</c>'s <c>RegisterCustomAppServices</c> so they run before
/// the app's own data processors. Uses <see cref="TypeNames.Written"/> with semantics when available so added type
/// names stay unambiguous.
/// </summary>
internal sealed class ProgramRegistrationUpdater(
    CSharpFile program,
    BlockSyntax originalBody,
    CSharpNames appNames,
    WrittenType dataProcessor,
    WrittenType dataWriteProcessor,
    WrittenType serviceDescriptor
)
{
    private const string DataProcessorFullName = "Altinn.App.Core.Features.IDataProcessor";
    private const string DataWriteProcessorFullName = "Altinn.App.Core.Features.IDataWriteProcessor";
    private const string ServiceDescriptorFullName = "Microsoft.Extensions.DependencyInjection.ServiceDescriptor";

    private readonly List<string> _registered = [];
    private readonly SortedSet<string> _imports = new(StringComparer.Ordinal);
    private CompilationUnitSyntax? _updated;

    public static ProgramRegistrationUpdater? Create(CSharpFile? program, IReadOnlyList<CSharpFile> files)
    {
        if (program is null || FindRegistrationBody(program.Root) is not { } body)
            return null;
        var allNames = CSharpNames.Of(files.Select(file => file.Root));
        var appFiles = files
            .Where(file =>
                !file.Path.Value.StartsWith(ProcessorPlanner.GeneratedFolderPrefix, StringComparison.Ordinal)
            )
            .ToList();
        var appNames = appFiles.Count == files.Count ? allNames : CSharpNames.Of(appFiles.Select(file => file.Root));
        return new(
            program,
            body,
            appNames,
            TypeNames.Written(DataProcessorFullName, body, program.Semantics, allNames),
            TypeNames.Written(DataWriteProcessorFullName, body, program.Semantics, allNames),
            TypeNames.Written(ServiceDescriptorFullName, body, program.Semantics, allNames)
        );
    }

    public bool TryRegister(string className)
    {
        // The app's own names only: the generated class is the type the name is to mean.
        var writtenClass = TypeNames.Written(
            $"{DataProcessorGenerator.GeneratedNamespace}.{className}",
            originalBody,
            program.Semantics,
            appNames
        );
        var rewriter = new Rewriter(
            className,
            writtenClass.Name.ToString(),
            dataProcessor.Name.ToString(),
            dataWriteProcessor.Name.ToString(),
            serviceDescriptor.Name.ToString()
        );
        if (rewriter.Visit(_updated ?? program.Root) is not CompilationUnitSyntax next || !rewriter.RegistrationAdded)
            return false;

        _registered.Add(className);
        foreach (var type in new[] { dataProcessor, dataWriteProcessor, serviceDescriptor, writtenClass })
        {
            if (type.Import is { } @namespace)
                _imports.Add(@namespace);
        }
        _updated = next;
        return true;
    }

    /// <summary>Applies all accumulated registrations to <c>App/Program.cs</c> when anything changed.</summary>
    public IReadOnlyList<string> Apply()
    {
        if (_updated is null)
            return [];

        var finalRoot = UsingDirectives.Add(_updated, _imports);
        if (finalRoot.ToFullString() == program.Root.ToFullString())
            return [];

        program.Replace(finalRoot);
        return _registered;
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

    private sealed class Rewriter(
        string className,
        string writtenClassName,
        string dataProcessorType,
        string dataWriteProcessorType,
        string serviceDescriptorType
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
            var update = CreateRegistrationStatement(0, serviceDescriptorType, dataProcessorType, writtenClassName);
            var create = CreateRegistrationStatement(
                1,
                serviceDescriptorType,
                dataWriteProcessorType,
                writtenClassName
            );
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
                && factory.ToString()
                    is "ServiceDescriptor"
                        or ServiceDescriptorFullName
                        or "global::" + ServiceDescriptorFullName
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
            string serviceDescriptor,
            string interfaceName,
            string classNameText
        )
        {
            var statement = SyntaxFactory.ParseStatement(
                $"services.Insert({index}, {serviceDescriptor}.Transient<{interfaceName}, {classNameText}>());"
            );

            if (statement is ExpressionStatementSyntax expressionStatement)
                return expressionStatement.WithLeadingTrivia().WithTrailingTrivia();

            throw new InvalidOperationException($"Failed to create registration statement for {classNameText}");
        }
    }
}
