using Altinn.Studio.Cli.Upgrade.Forms;
using Altinn.Studio.Common.Domain.App;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Altinn.Studio.Cli.Upgrade.V8ToV9;

/// <summary>
/// <para>Removes the app's own calls that v9 makes in their place, and that would otherwise stop the app:</para>
/// <list type="bullet">
/// <item><c>LoadAppConfig(args)</c>, which v9 does not have. The libraries set up the app's configuration
/// themselves.</item>
/// <item><c>AddAzureKeyVaultAsConfigProvider()</c>, which v9 does not have. The runtime writes the app's secrets into
/// its configuration, and <c>secrets</c> in <c>deployment/app.yaml</c> says which shared secrets it reads.</item>
/// <item><c>AddUserSecrets&lt;T&gt;()</c> for a <c>T</c> of the app. ASP.NET Core already loads the app's user secrets
/// in Development. A second source added after the libraries' would let the secrets override values the runtime owns,
/// and the libraries refuse to start with one.</item>
/// </list>
/// <para>An <c>if</c>, an <c>else</c> or a <c>ConfigureAppConfiguration</c> call that the removal leaves empty goes
/// too. A call that is part of a larger expression is left for a person.</para>
/// </summary>
/// <remarks>
/// With the project loaded, the compiler says which method a call is and where <c>T</c> is declared. Without it,
/// <c>LoadAppConfig</c> and <c>AddAzureKeyVaultAsConfigProvider</c> are the library's where the file or the project
/// file imports their namespace, and are left for a person where neither does. <c>T</c> is the app's when the app declares a type of that name. A name the app declares
/// a method of is the app's own.
/// </remarks>
internal sealed class AppConfigurationCalls : IMigration
{
    private const string LoadAppConfig = "LoadAppConfig";
    private const string LoadAppConfigNamespace = "Altinn.App.Core.Extensions";
    private const string AddKeyVault = "AddAzureKeyVaultAsConfigProvider";
    private const string AddKeyVaultNamespace = "Altinn.App.Api.Extensions";
    private const string AddUserSecrets = "AddUserSecrets";
    private const string UserSecretsExtensions =
        "Microsoft.Extensions.Configuration.UserSecretsConfigurationExtensions";
    private static readonly IReadOnlySet<string> _methods = new HashSet<string>(StringComparer.Ordinal)
    {
        LoadAppConfig,
        AddUserSecrets,
        AddKeyVault,
    };

    public string Id => "csharp.appConfigurationCalls";
    public string Name => "App configuration calls";
    public string CleanMessage => "No LoadAppConfig(), AddAzureKeyVaultAsConfigProvider() or AddUserSecrets<T>() calls";

    public void Define(MigrationBuilder migration)
    {
        var project = migration.Reads(FormsAppFiles.Project);
        var code = migration.Edits(V8Code.Files);
        migration.Runs(run =>
        {
            // The project file can import the namespaces in every file.
            var global = run.Read(project) is { } projectFile
                ? ProjectGlobalUsings.Of(ProjectFile.Read(projectFile.Document))
                : new HashSet<string>(StringComparer.Ordinal);
            var files = run.Open(code);
            // Only a file with one of the names can call or declare one of the methods.
            var withCalls = files.Where(file => CSharpFileIndex.Of(file.Root).HasAnyIdentifier(_methods)).ToList();
            if (withCalls.Count == 0)
                return;

            var roots = files.Select(file => file.Root).ToList();
            var names = CSharpNames.Of(roots);
            var appMethods = withCalls
                .SelectMany(file => file.Root.DescendantNodes().OfType<MethodDeclarationSyntax>())
                .Select(method => method.Identifier.Text)
                .Where(_methods.Contains)
                .ToHashSet(StringComparer.Ordinal);
            // Top-level statements declare the app's Program class without naming it.
            bool topLevel = roots.Any(root => root.Members.OfType<GlobalStatementSyntax>().Any());

            foreach (var file in withCalls)
            {
                var removed = new List<StatementSyntax>();
                foreach (var call in file.Root.DescendantNodes().OfType<InvocationExpressionSyntax>())
                {
                    if (
                        Reason(call, file.Semantics, names, global, appMethods, topLevel)
                        is not var (method, reason, sure)
                    )
                        continue;

                    var evidence = CSharpFile.At(file.Path, call, method);
                    if (!sure || Statement(call) is not { } statement)
                    {
                        var which = sure ? "" : $" if it is the {method} of Altinn.App.Core";
                        run.Report(
                            Finding.Manual(
                                "csharp.rewrite.appConfigurationCall.manual",
                                $"Remove `{call}` from {file.Path}{which}. {reason}",
                                [evidence]
                            )
                        );
                        continue;
                    }

                    removed.Add(statement);
                    run.Report(
                        Finding.Changed(
                            "csharp.rewrite.appConfigurationCall",
                            $"Removed `{call}` from {file.Path}. {reason}",
                            [evidence]
                        )
                    );
                }

                if (removed.Count > 0)
                    file.Replace(Remove(file.Root, removed));
            }
        });
    }

    // The method a call makes, why it goes and whether it surely is that method, or nothing when the call stays.
    private static (string Method, string Reason, bool Sure)? Reason(
        InvocationExpressionSyntax call,
        SemanticModel? semantics,
        CSharpNames names,
        IReadOnlySet<string> global,
        HashSet<string> appMethods,
        bool topLevel
    )
    {
        if (call.Expression is not MemberAccessExpressionSyntax { Name: var name })
            return null;

        var bound = semantics?.GetSymbolInfo(call).BoundOrFirstCandidate() is IMethodSymbol symbol
            ? symbol.ReducedFrom ?? symbol
            : null;
        switch (name)
        {
            case IdentifierNameSyntax { Identifier.ValueText: LoadAppConfig }:
                const string Why = "v9 sets up the app's configuration itself.";
                if (bound is not null)
                    return AppLibrary.Declares(bound) ? (LoadAppConfig, Why, true) : null;
                return appMethods.Contains(LoadAppConfig)
                    ? null
                    : (LoadAppConfig, Why, Imports(call, LoadAppConfigNamespace, names, global));

            case IdentifierNameSyntax { Identifier.ValueText: AddKeyVault } when call.ArgumentList.Arguments.Count == 0:
                const string Secrets =
                    "v9 does not read Key Vault. The runtime writes the app's secrets into its configuration, and "
                    + "secrets in deployment/app.yaml says which of the service owner's shared secrets the app reads.";
                if (bound is not null)
                    return AppLibrary.Declares(bound) ? (AddKeyVault, Secrets, true) : null;
                return appMethods.Contains(AddKeyVault)
                    ? null
                    : (AddKeyVault, Secrets, Imports(call, AddKeyVaultNamespace, names, global));

            case GenericNameSyntax { Identifier.ValueText: AddUserSecrets, TypeArgumentList.Arguments: [var type] }:
                bool appSecrets = bound is not null
                    ? bound.ContainingType.OriginalDefinition.ToDisplayString() == UserSecretsExtensions
                        && semantics?.GetTypeInfo(type).Type is { } declared
                        && SymbolEqualityComparer.Default.Equals(
                            declared.ContainingAssembly,
                            semantics.Compilation.Assembly
                        )
                    : !appMethods.Contains(AddUserSecrets) && DeclaredByTheApp(type, names, topLevel);
                return appSecrets
                    ? (
                        AddUserSecrets,
                        "ASP.NET Core already loads the app's user secrets in Development, below the values the "
                            + "runtime owns, and the v9 libraries refuse to start with a source added after theirs.",
                        true
                    )
                    : null;

            default:
                return null;
        }
    }

    private static bool Imports(SyntaxNode at, string @namespace, CSharpNames names, IReadOnlySet<string> global) =>
        global.Contains(@namespace) || names.Imports(at, @namespace);

    private static bool DeclaredByTheApp(TypeSyntax type, CSharpNames names, bool topLevel)
    {
        var simple = type switch
        {
            QualifiedNameSyntax qualified => qualified.Right.Identifier.ValueText,
            AliasQualifiedNameSyntax alias => alias.Name.Identifier.ValueText,
            SimpleNameSyntax plain => plain.Identifier.ValueText,
            _ => null,
        };
        return simple is not null && (names.Declares(simple) || (topLevel && simple == "Program"));
    }

    // The statement the call is, or the ConfigureAppConfiguration statement whose lambda is only the call.
    private static StatementSyntax? Statement(InvocationExpressionSyntax call) =>
        call.Parent switch
        {
            ExpressionStatementSyntax statement => statement,
            LambdaExpressionSyntax lambda when lambda.ExpressionBody == call => ConfigureStatement(lambda),
            _ => null,
        };

    // Removes the statements, and an if, an else, a block or a ConfigureAppConfiguration statement that has nothing
    // left in it.
    private static CompilationUnitSyntax Remove(CompilationUnitSyntax root, List<StatementSyntax> statements)
    {
        var removed = statements.ToHashSet<SyntaxNode>();
        var tops = statements.Select(statement => Top(statement, removed)).Distinct().ToList();
        // A statement inside another that goes is removed with it.
        var targets = tops.Where(node => !tops.Any(other => other != node && other.Contains(node)))
            .SelectMany<SyntaxNode, SyntaxNode>(node =>
                // A body that has nothing left keeps its braces.
                node is BlockSyntax block
                && !InList(block)
                    ? block.Statements
                    : [node]
            )
            .ToList();
        var tracked = root.TrackNodes(targets);
        foreach (var target in targets)
        {
            var current = Current(tracked, target);
            if (current is StatementSyntax && !InList(current))
            {
                // The branch of an if with an else, or the body of a loop, written without braces.
                tracked = tracked.ReplaceNode(current, SyntaxFactory.Block().WithTriviaFrom(current));
                continue;
            }

            // A comment above the call stays. The call's line and its indentation go.
            var leading = current.GetLeadingTrivia();
            if (leading.Any(IsComment))
            {
                var kept = leading.Reverse().SkipWhile(trivia => trivia.IsKind(SyntaxKind.WhitespaceTrivia)).Reverse();
                tracked = tracked.ReplaceNode(current, current.WithLeadingTrivia(kept));
                current = Current(tracked, target);
            }
            tracked =
                tracked.RemoveNode(
                    current,
                    leading.Any(IsComment) ? SyntaxRemoveOptions.KeepLeadingTrivia : SyntaxRemoveOptions.KeepNoTrivia
                ) ?? throw new InvalidOperationException("The file has nothing left.");
        }
        return tracked;
    }

    // The node in the tree as changed so far, with the wrapper of a top-level statement.
    private static SyntaxNode Current(CompilationUnitSyntax tracked, SyntaxNode target)
    {
        var current = tracked.GetCurrentNode(target) ?? throw new InvalidOperationException("A call was lost.");
        return current.Parent is GlobalStatementSyntax global ? global : current;
    }

    private static bool IsComment(SyntaxTrivia trivia) =>
        trivia.IsKind(SyntaxKind.SingleLineCommentTrivia) || trivia.IsKind(SyntaxKind.MultiLineCommentTrivia);

    // The outermost node that has nothing left in it when the statement goes.
    private static SyntaxNode Top(SyntaxNode statement, HashSet<SyntaxNode> removed)
    {
        var node = statement;
        while (Holder(node) is { } holder && Gone(holder, removed))
            node = holder;
        return node.Parent is ElseClauseSyntax elseClause ? elseClause : node;
    }

    // The statement that holds a statement. The ConfigureAppConfiguration statement holds the body of its lambda.
    private static SyntaxNode? Holder(SyntaxNode node) =>
        node.Parent switch
        {
            BlockSyntax block => block,
            IfStatementSyntax ifStatement => ifStatement,
            ElseClauseSyntax { Parent: IfStatementSyntax ifStatement } => ifStatement,
            LambdaExpressionSyntax lambda => ConfigureStatement(lambda),
            _ => null,
        };

    private static bool Gone(SyntaxNode node, HashSet<SyntaxNode> removed) =>
        removed.Contains(node)
        || node switch
        {
            BlockSyntax block => block.Statements.Count > 0
                && block.Statements.All(statement => Gone(statement, removed)),
            IfStatementSyntax ifStatement => Gone(ifStatement.Statement, removed)
                && (ifStatement.Else is null || Gone(ifStatement.Else.Statement, removed)),
            ExpressionStatementSyntax statement => ConfigureLambda(statement)?.Block is { } body && Gone(body, removed),
            _ => false,
        };

    // Whether a node is one of a list of statements, which it can be removed from.
    private static bool InList(SyntaxNode node) =>
        node.Parent is BlockSyntax or SwitchSectionSyntax or GlobalStatementSyntax;

    // The statement that is only a ConfigureAppConfiguration call with this lambda.
    private static ExpressionStatementSyntax? ConfigureStatement(LambdaExpressionSyntax lambda) =>
        lambda.FirstAncestorOrSelf<ExpressionStatementSyntax>() is { } statement && ConfigureLambda(statement) == lambda
            ? statement
            : null;

    private static LambdaExpressionSyntax? ConfigureLambda(ExpressionStatementSyntax statement) =>
        statement.Expression
            is InvocationExpressionSyntax
            {
                Expression: MemberAccessExpressionSyntax { Name.Identifier.ValueText: "ConfigureAppConfiguration" },
                ArgumentList.Arguments: [.., { Expression: LambdaExpressionSyntax lambda }],
            }
            ? lambda
            : null;
}
