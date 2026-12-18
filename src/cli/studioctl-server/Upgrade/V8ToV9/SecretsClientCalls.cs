using Altinn.Studio.Cli.Upgrade.Forms;
using Altinn.Studio.Common.Domain.App;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Altinn.Studio.Cli.Upgrade.V8ToV9;

/// <summary>
/// <para>v9 has no <c>ISecretsClient</c>. The runtime writes the app's secrets into its configuration, under the key
/// each secret's name gives (<see cref="AppSecretNames"/>), and code reads a secret like any other setting. Code that was
/// given an <c>ISecretsClient</c> is given the app's <c>IConfiguration</c>, and a call that read a secret reads its
/// key: <c>await secrets.GetSecretAsync("Section--Key")</c> becomes <c>secrets["Section:Key"]</c>.</para>
/// <para>A field, property, parameter or local declared as an <c>ISecretsClient</c> is declared as an
/// <c>IConfiguration</c>. A call of <c>GetSecretAsync</c> on one of them is rewritten when the secret's name is sure and
/// the result is read at once: awaited, or through <c>Result</c> or <c>GetAwaiter().GetResult()</c>. A person rewrites
/// the other calls, and is told what to write. A file that implements <c>ISecretsClient</c> is left whole for a
/// person.</para>
/// </summary>
/// <remarks>
/// <para>With the project, a name is sure when the compiler gives it as a constant, or when it is a readonly field or a
/// local that is only ever given a constant. Without the project, a declaration is an <c>ISecretsClient</c> by what the
/// file imports, a call is rewritten only on a name that its member or type declares as one, and a name is sure only
/// where it is written as a string.</para>
/// <para>It runs before the migrations that move names to v9, while the code still compiles against v8, where
/// <c>GetSecretAsync</c> is the name of the method.</para>
/// </remarks>
internal sealed class SecretsClientCalls : IMigration
{
    private const string SecretsNamespace = "Altinn.App.Core.Internal.Secrets";
    private const string SecretsClientName = "ISecretsClient";
    private const string SecretsClient = SecretsNamespace + "." + SecretsClientName;
    private const string Configuration = "Microsoft.Extensions.Configuration.IConfiguration";
    private const string GetSecretAsync = "GetSecretAsync";

    private static readonly IReadOnlySet<string> _names = ApiUses.Names(SecretsClientName, GetSecretAsync);

    public string Id => "csharp.secretsClient";
    public string Name => "ISecretsClient";
    public string CleanMessage => "No ISecretsClient to replace with configuration";

    public void Define(MigrationBuilder migration)
    {
        var code = migration.Edits(V8Code.Files);
        migration.Runs(run =>
        {
            var files = run.Open(code);
            var withNames = files
                .Where(file =>
                    CSharpFileIndex.Of(file.Root) is var index
                    && (index.HasAnyIdentifier(_names) || index.HasNamespaceTokens(SecretsNamespace))
                )
                .ToList();
            if (withNames.Count == 0)
                return;

            var names = CSharpNames.Of(files.Select(file => file.Root));
            var whole = new HashSet<string>(StringComparer.Ordinal);
            foreach (var file in withNames)
            {
                var implementations = file
                    .Root.DescendantNodes()
                    .OfType<BaseTypeSyntax>()
                    .Where(type => IsSecretsClient(type.Type, file.Semantics, names))
                    .ToList();
                if (implementations.Count == 0)
                    continue;
                whole.Add(file.Path.Value);
                run.Report(
                    Finding.Manual(
                        "csharp.rewrite.secretsClientImplementation",
                        $"{file.Path} implements ISecretsClient, which v9 removes. A v9 app reads its secrets through "
                            + "IConfiguration, where a secret named Section--Key is the key Section:Key. Remove the "
                            + "implementation, give the code that uses it an IConfiguration, and run the upgrade again.",
                        [.. implementations.Select(type => CSharpFile.At(file.Path, type, SecretsClientName))]
                    )
                );
            }

            foreach (var file in withNames.Where(file => !whole.Contains(file.Path.Value)))
                Rewrite(run, file, names, whole);
        });
    }

    private static void Rewrite(MigrationRun run, CSharpFile file, CSharpNames names, HashSet<string> whole)
    {
        var semantics = file.Semantics;
        var types = file
            .Root.DescendantNodes()
            .OfType<TypeSyntax>()
            .Where(type => DeclaredType(type) && IsSecretsClient(type, semantics, names))
            .ToList();

        var calls = new List<(SyntaxNode Whole, ExpressionSyntax Read, InvocationExpressionSyntax Call)>();
        var manual = new List<Finding>();
        foreach (var call in file.Root.DescendantNodes().OfType<InvocationExpressionSyntax>())
        {
            if (
                AppLibrary.Call(call) is not var (receiver, method)
                || method.Identifier.ValueText != GetSecretAsync
                || !ReadsASecret(call, receiver, semantics, names)
            )
                continue;

            var evidence = CSharpFile.At(file.Path, method, GetSecretAsync);
            var name = call.ArgumentList.Arguments is [{ RefKindKeyword.RawKind: 0, NameColon: null } only]
                ? SureName(only.Expression, semantics)
                : null;
            var key = name is null ? null : AppSecretNames.ConfigurationKey(name);
            var readAt = ReadAtOnce(call);
            bool changed = Changed(receiver, semantics, names, whole);
            if (changed && call.Expression is MemberAccessExpressionSyntax && key is not null && readAt is not null)
            {
                var argument = call.ArgumentList.Arguments[0].Expression;
                // A name that is its own key keeps the constant it is written with.
                ExpressionSyntax keyExpression =
                    key == name
                        ? argument.WithoutTrivia()
                        : SyntaxFactory.LiteralExpression(
                            SyntaxKind.StringLiteralExpression,
                            SyntaxFactory.Literal(key)
                        );
                var readKey = SyntaxFactory.ElementAccessExpression(
                    receiver.WithoutTrivia(),
                    SyntaxFactory.BracketedArgumentList(
                        SyntaxFactory.SingletonSeparatedList(SyntaxFactory.Argument(keyExpression))
                    )
                );
                calls.Add((readAt, readKey, call));
                continue;
            }

            string read = key is null ? "configuration[key]" : $"configuration[\"{key}\"]";
            string problem = true switch
            {
                _ when !changed =>
                    "The call is not made on a field, property, parameter or local declared as an ISecretsClient, so "
                        + $"the upgrade cannot give it an IConfiguration. Read the secret from IConfiguration: {read}.",
                _ when call.Expression is not MemberAccessExpressionSyntax =>
                    $"Read the secret from the IConfiguration: {read}.",
                _ when key is null && name is not null =>
                    $"\"{name}\" is not a name the vault can have. Read the secret from the IConfiguration under the "
                        + "key the vault's name gives, with : for each --.",
                _ when key is null =>
                    "The upgrade cannot tell the name of the secret. Read it from the IConfiguration under the key its "
                        + "name gives, with : for each --, such as configuration[\"Section:Key\"] for Section--Key. "
                        + "deployment/app.yaml lists the secrets the app reads in secrets.names.",
                _ => $"The result is not read at once. IConfiguration gives the value without a task: {read}.",
            };
            manual.Add(
                Finding.Manual(
                    "csharp.rewrite.secretsClientCall",
                    $"Rewrite `{call}` in {file.Path}. {problem}",
                    [evidence]
                )
            );
        }

        foreach (var finding in manual)
            run.Report(finding);
        if (types.Count == 0 && calls.Count == 0)
        {
            var withoutUsings = WithoutSecretsUsings(file.Root);
            if (withoutUsings == file.Root)
                return;
            file.Replace(withoutUsings);
            run.Report(
                Finding.Changed(
                    "csharp.rewrite.secretsNamespace",
                    $"Removed the using directive for {SecretsNamespace}, which v9 does not have, from {file.Path}.",
                    [new Evidence(file.Path)]
                )
            );
            return;
        }

        var imports = new SortedSet<string>(StringComparer.Ordinal);
        var replacements = new Dictionary<SyntaxNode, SyntaxNode>();
        foreach (var type in types)
            replacements[type] = Retyped(type, semantics, names, imports);
        foreach (var (wholeCall, readKey, _) in calls)
            replacements[wholeCall] = readKey.WithTriviaFrom(wholeCall);
        // A call that is rewritten has a constant or a name as its argument, so no replaced node is inside another.
        var root = file.Root.ReplaceNodes(replacements.Keys, (original, _) => replacements[original]);
        root = WithoutSecretsUsings(root);
        file.Replace(UsingDirectives.Add(root, imports));

        string message = (types.Count, calls.Count) switch
        {
            (_, 0) => $"Replaced ISecretsClient with IConfiguration in {file.Path}.",
            (0, var read) => $"Read {read} secret(s) from IConfiguration in {file.Path}.",
            (_, var read) =>
                $"Replaced ISecretsClient with IConfiguration in {file.Path}, and read {read} secret(s) from it.",
        };
        run.Report(
            Finding.Changed(
                "csharp.rewrite.secretsFromConfiguration",
                message
                    + " The runtime writes the app's secrets into its configuration, where a secret named Section--Key "
                    + "is the key Section:Key.",
                [
                    .. types.Take(1).Select(type => CSharpFile.At(file.Path, type, SecretsClientName)),
                    .. calls.Select(call => CSharpFile.At(file.Path, call.Call, GetSecretAsync)),
                ]
            )
        );
    }

    // The type of a field, property, parameter or local, written out.
    private static bool DeclaredType(TypeSyntax type)
    {
        var declared = type.Parent is NullableTypeSyntax nullable ? nullable : type;
        if (type is NullableTypeSyntax || declared.Parent is null)
            return false;
        return declared.Parent switch
        {
            VariableDeclarationSyntax variable => variable.Type == declared
                && !variable.Type.IsVar
                && variable.Parent is FieldDeclarationSyntax or LocalDeclarationStatementSyntax,
            PropertyDeclarationSyntax property => property.Type == declared,
            ParameterSyntax parameter => parameter.Type == declared,
            _ => false,
        };
    }

    private static bool IsSecretsClient(TypeSyntax type, SemanticModel? semantics, CSharpNames names)
    {
        if (semantics is null)
            return names.Refers(type, SecretsClient);
        return IsSecretsClient(semantics.GetTypeInfo(type).Type);
    }

    private static bool IsSecretsClient(ITypeSymbol? type) =>
        type is INamedTypeSymbol { Name: SecretsClientName } named
        && named.ContainingNamespace.ToDisplayString() == SecretsNamespace
        && AppLibrary.Declares(named);

    // Whether the call is ISecretsClient.GetSecretAsync of the library: by what the compiler binds, or without the project
    // by a declaration of the receiver as one in the same member or type.
    private static bool ReadsASecret(
        InvocationExpressionSyntax call,
        ExpressionSyntax receiver,
        SemanticModel? semantics,
        CSharpNames names
    )
    {
        if (semantics is not null)
            return semantics.GetSymbolInfo(call).Symbol is IMethodSymbol method
                && (
                    IsSecretsClient(method.ContainingType)
                    || method.ContainingType.AllInterfaces.Any(IsSecretsClient) && AppLibrary.Declares(method)
                );
        return receiver is IdentifierNameSyntax or MemberAccessExpressionSyntax { Expression: ThisExpressionSyntax }
            && DeclaredAsSecretsClient(receiver, names);
    }

    // Whether the receiver is a field, property, parameter or local whose every declaration this migration changes.
    private static bool Changed(
        ExpressionSyntax receiver,
        SemanticModel? semantics,
        CSharpNames names,
        HashSet<string> whole
    )
    {
        if (receiver is not (IdentifierNameSyntax or MemberAccessExpressionSyntax { Expression: ThisExpressionSyntax }))
            return false;
        if (semantics is null)
            return DeclaredAsSecretsClient(receiver, names);
        if (
            semantics.GetSymbolInfo(receiver).Symbol is not { } symbol
            || symbol is not (IFieldSymbol or IPropertySymbol or IParameterSymbol or ILocalSymbol)
        )
            return false;
        var declarations = symbol.DeclaringSyntaxReferences;
        return declarations.Length > 0
            && declarations.All(reference =>
                !whole.Contains(reference.SyntaxTree.FilePath)
                && TypeOf(reference.GetSyntax()) is { } type
                && DeclaredType(type is NullableTypeSyntax nullable ? nullable.ElementType : type)
                && IsSecretsClient(semantics.Compilation.GetSemanticModel(reference.SyntaxTree).GetTypeInfo(type).Type)
            );
    }

    private static bool DeclaredAsSecretsClient(ExpressionSyntax receiver, CSharpNames names)
    {
        var declared = CSharpNames.Declarations(receiver);
        return declared.Count > 0 && declared.All(type => type is not null && names.Refers(type, SecretsClient));
    }

    private static TypeSyntax? TypeOf(SyntaxNode declaration) =>
        declaration switch
        {
            VariableDeclaratorSyntax { Parent: VariableDeclarationSyntax variable } => variable.Type,
            PropertyDeclarationSyntax property => property.Type,
            ParameterSyntax parameter => parameter.Type,
            _ => null,
        };

    // The expression whose value is the secret: the awaited call, or the call followed by Result or
    // GetAwaiter().GetResult(). Null when the code uses the task itself.
    private static ExpressionSyntax? ReadAtOnce(InvocationExpressionSyntax call)
    {
        if (call.Parent is AwaitExpressionSyntax awaited)
            return awaited;
        if (
            call.Parent is MemberAccessExpressionSyntax { Name.Identifier.ValueText: "ConfigureAwait" } configure
            && configure.Expression == call
            && configure.Parent is InvocationExpressionSyntax { Parent: AwaitExpressionSyntax configured }
        )
            return configured;
        if (
            call.Parent is MemberAccessExpressionSyntax { Name.Identifier.ValueText: "Result" } result
            && result.Expression == call
            && result.Parent is not AssignmentExpressionSyntax
        )
            return result;
        if (
            call.Parent is MemberAccessExpressionSyntax { Name.Identifier.ValueText: "GetAwaiter" } awaiter
            && awaiter.Expression == call
            && awaiter.Parent is InvocationExpressionSyntax { ArgumentList.Arguments.Count: 0 } getAwaiter
            && getAwaiter.Parent is MemberAccessExpressionSyntax { Name.Identifier.ValueText: "GetResult" } getResult
            && getResult.Parent is InvocationExpressionSyntax { ArgumentList.Arguments.Count: 0 } value
        )
            return value;
        return null;
    }

    // The name of the secret when it is sure: a constant, or with the project a field or a local that is only ever given
    // a sure name where it is declared.
    private static string? SureName(ExpressionSyntax argument, SemanticModel? semantics, int depth = 0)
    {
        if (semantics is null)
            return argument is LiteralExpressionSyntax literal && literal.IsKind(SyntaxKind.StringLiteralExpression)
                ? literal.Token.ValueText
                : null;
        if (semantics.GetConstantValue(argument) is { HasValue: true, Value: string constant })
            return constant;
        if (depth >= 3)
            return null;
        return semantics.GetSymbolInfo(argument).Symbol switch
        {
            IFieldSymbol { DeclaringSyntaxReferences: [var reference] } field => OnlyInitialized(
                field,
                reference,
                semantics.Compilation,
                depth
            ),
            ILocalSymbol { DeclaringSyntaxReferences: [var reference] } local => OnlyInitialized(
                local,
                reference,
                semantics.Compilation,
                depth
            ),
            _ => null,
        };
    }

    // The sure name a field or local is initialized with, when nothing else is ever assigned to it. A readonly field can
    // only be assigned in the constructors of its type, another field anywhere in the app, and a local only in its
    // member.
    private static string? OnlyInitialized(
        ISymbol symbol,
        SyntaxReference reference,
        Compilation compilation,
        int depth
    )
    {
        if (reference.GetSyntax() is not VariableDeclaratorSyntax { Initializer.Value: var value } declarator)
            return null;
        var model = compilation.GetSemanticModel(reference.SyntaxTree);
        if (SureName(value, model, depth + 1) is not { } name)
            return null;
        IEnumerable<SyntaxNode> scopes = symbol switch
        {
            IFieldSymbol { IsReadOnly: true } field => field.ContainingType.DeclaringSyntaxReferences.Select(type =>
                type.GetSyntax()
            ),
            IFieldSymbol => compilation.SyntaxTrees.Select(tree => tree.GetRoot()),
            _ =>
            [
                declarator
                    .Ancestors()
                    .First(node =>
                        node
                            is BaseMethodDeclarationSyntax
                                or AccessorDeclarationSyntax
                                or LocalFunctionStatementSyntax
                                or AnonymousFunctionExpressionSyntax
                                or CompilationUnitSyntax
                    ),
            ],
        };
        foreach (var scope in scopes)
        {
            var scopeModel = compilation.GetSemanticModel(scope.SyntaxTree);
            foreach (var written in Writes(scope))
            {
                if (SymbolEqualityComparer.Default.Equals(scopeModel.GetSymbolInfo(written).Symbol, symbol))
                    return null;
            }
        }
        return name;
    }

    // The expressions code assigns to, or passes by reference.
    private static IEnumerable<ExpressionSyntax> Writes(SyntaxNode scope) =>
        scope
            .DescendantNodes()
            .Select(node =>
                node switch
                {
                    AssignmentExpressionSyntax assignment => assignment.Left,
                    ArgumentSyntax { RefKindKeyword.RawKind: not 0 } argument => argument.Expression,
                    _ => null,
                }
            )
            .OfType<ExpressionSyntax>();

    private static SyntaxNode Retyped(
        TypeSyntax original,
        SemanticModel? semantics,
        CSharpNames names,
        ISet<string> imports
    )
    {
        if (original is QualifiedNameSyntax or AliasQualifiedNameSyntax)
        {
            var global = original.ToString().StartsWith("global::", StringComparison.Ordinal) ? "global::" : "";
            return SyntaxFactory.ParseName(global + Configuration).WithTriviaFrom(original);
        }
        // Without the project, the name alone where nothing the file has in scope takes it. The web SDK imports the
        // namespace in every file.
        var written = semantics is null
            ? TypeNames.OfTheNewLibrary(Configuration, original, names)
            : TypeNames.Written(Configuration, original, semantics, names);
        if (written.Import is { } @namespace)
            imports.Add(@namespace);
        return written.Name.WithTriviaFrom(original);
    }

    // v9 has no Altinn.App.Core.Internal.Secrets, so a using directive for it does not compile. It stays while the file
    // names ISecretsClient, for a person to see what is left.
    private static CompilationUnitSyntax WithoutSecretsUsings(CompilationUnitSyntax root)
    {
        if (root.DescendantTokens().Any(token => token.ValueText == SecretsClientName))
            return root;
        var directives = root.DescendantNodes()
            .OfType<UsingDirectiveSyntax>()
            .Where(directive =>
                directive.Alias is null
                && directive.StaticKeyword.IsKind(SyntaxKind.None)
                && directive.Name?.ToString() is SecretsNamespace or "global::" + SecretsNamespace
            )
            .ToList();
        return directives.Count == 0
            ? root
            : RedundantUsings.WithoutBlankLinesAtTheTop(
                UsingDirectives.RemoveTracked(root.TrackNodes(directives), directives)
            );
    }
}
