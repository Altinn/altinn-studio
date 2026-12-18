using Altinn.Studio.Cli.Upgrade.Forms;
using Altinn.Studio.Common.Domain.App;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Altinn.Studio.Cli.Upgrade.V8ToV9;

/// <summary>
/// v9 drops the <c>Async</c> suffix from methods of the app library: the providers and services of options and data
/// lists, <c>IExternalApiClient</c>, <c>IProcessExclusiveGateway.FilterAsync</c>, <c>ISecretsClient</c>,
/// <c>JsonSerializerPermissive</c>, <c>ModelDeserializer</c> and <c>LayoutEvaluator.RemoveHiddenDataAsync</c>. The
/// code of the app is renamed to match where the method is the library's. A method of the same name in .NET or another
/// library keeps it.
/// </summary>
/// <remarks>
/// <para>
/// With the project, a name is renamed where the compiler says it is the library's method, or the app's
/// implementation of one, so an implementation and the calls to it are renamed together. Without it, a method is
/// renamed where the type it is in implements the library's interface by name, and a call where it is made on a
/// static class of the library by name. A person is told about the other places in a file that names a type with such
/// a method. One that is missed does not compile against v9.
/// </para>
/// <para>
/// <c>LayoutEvaluator</c> has no overload in v9 that leaves out <c>evaluateRemoveWhenHidden</c>, and none that is
/// synchronous. The two of v8 passed <c>false</c>, so a call of either gets that argument, and a synchronous call that
/// is a statement in an async method or function is awaited. A person changes the other synchronous calls.
/// </para>
/// </remarks>
internal sealed class AsyncSuffixApis : IMigration
{
    private const string LayoutEvaluator = "Altinn.App.Core.Internal.Expressions.LayoutEvaluator";
    private const string RemoveHiddenData = "RemoveHiddenData";
    private const string RemoveHiddenDataAsync = "RemoveHiddenDataAsync";

    private static readonly string[] _secretsClient =
    [
        "Altinn.App.Core.Internal.Secrets.ISecretsClient",
        "Altinn.App.Core.Infrastructure.Clients.KeyVault.SecretsClient",
        "Altinn.App.Core.Infrastructure.Clients.KeyVault.SecretsLocalClient",
    ];

    private static readonly Dictionary<string, Renamed> _renamed = new(StringComparer.Ordinal)
    {
        ["DeserializeAsync"] = new(
            "Deserialize",
            Static: ["Altinn.App.Core.Helpers.JsonSerializerPermissive"],
            Types: ["Altinn.App.Core.Helpers.Serialization.ModelDeserializer"]
        ),
        ["FilterAsync"] = new("Filter", Interfaces: ["Altinn.App.Core.Features.IProcessExclusiveGateway"]),
        ["GetAppOptionsAsync"] = new(
            "GetAppOptions",
            Interfaces:
            [
                "Altinn.App.Core.Features.IAppOptionsProvider",
                "Altinn.App.Core.Features.Options.Altinn3LibraryCodeList.IAltinn3LibraryCodeListService",
            ]
        ),
        ["GetCachedCodeListResponseAsync"] = new(
            "GetCachedCodeListResponse",
            Interfaces: ["Altinn.App.Core.Features.Options.Altinn3LibraryCodeList.IAltinn3LibraryCodeListService"]
        ),
        ["GetCertificateAsync"] = new("GetCertificate", Interfaces: _secretsClient[..1], Types: _secretsClient[1..]),
        ["GetDataListAsync"] = new(
            "GetDataList",
            Interfaces:
            [
                "Altinn.App.Core.Features.IDataListProvider",
                "Altinn.App.Core.Features.DataLists.IDataListsService",
            ]
        ),
        ["GetExternalApiDataAsync"] = new(
            "GetExternalApiData",
            Interfaces: ["Altinn.App.Core.Features.ExternalApi.IExternalApiClient"]
        ),
        ["GetInstanceAppOptionsAsync"] = new(
            "GetInstanceAppOptions",
            Interfaces: ["Altinn.App.Core.Features.IInstanceAppOptionsProvider"]
        ),
        ["GetInstanceDataListAsync"] = new(
            "GetInstanceDataList",
            Interfaces: ["Altinn.App.Core.Features.IInstanceDataListProvider"]
        ),
        ["GetKeyAsync"] = new("GetKey", Interfaces: _secretsClient[..1], Types: _secretsClient[1..]),
        ["GetOptionsAsync"] = new("GetOptions", Interfaces: ["Altinn.App.Core.Features.Options.IAppOptionsService"]),
        ["GetSecretAsync"] = new("GetSecret", Interfaces: _secretsClient[..1], Types: _secretsClient[1..]),
        ["ReadOptionsFromFileAsync"] = new(
            "ReadOptionsFromFile",
            Interfaces: ["Altinn.App.Core.Features.Options.IAppOptionsFileHandler"]
        ),
        [RemoveHiddenDataAsync] = new(RemoveHiddenData, Static: [LayoutEvaluator]),
    };

    private static readonly HashSet<string> _renamedKeys = _renamed.Keys.ToHashSet(StringComparer.Ordinal);

    private static readonly ArgumentSyntax _evaluateRemoveWhenHidden = SyntaxFactory
        .ParseArgumentList("(evaluateRemoveWhenHidden: false)")
        .Arguments[0];

    public string Id => "csharp.asyncSuffixApis";
    public string Name => "Async suffix";
    public string CleanMessage => "No renamed Async SDK methods in use";

    public void Define(MigrationBuilder migration)
    {
        var code = migration.Edits(V8Code.Files);
        migration.Runs(run =>
        {
            var files = run.Open(code);
            var names = CSharpNames.Of(files.Select(file => file.Root));
            foreach (var file in files)
            {
                var index = CSharpFileIndex.Of(file.Root);
                var hasRenamed = index.HasAnyIdentifier(_renamedKeys);
                var hasSyncRemoveHidden = index.HasIdentifier(RemoveHiddenData);
                if (!hasRenamed && !hasSyncRemoveHidden)
                    continue;

                var found = new Found();
                HashSet<string>? mentioned = null;
                if (hasRenamed)
                {
                    foreach (var token in file.Root.DescendantTokens())
                    {
                        if (
                            token.IsKind(SyntaxKind.IdentifierToken)
                            && _renamed.TryGetValue(token.ValueText, out var renamed)
                            && token.Parent is SimpleNameSyntax or MethodDeclarationSyntax
                        )
                            Decide(file, names, ref mentioned, token, renamed, found);
                    }
                }
                if (hasSyncRemoveHidden)
                {
                    foreach (var call in file.Root.DescendantNodes().OfType<InvocationExpressionSyntax>())
                    {
                        if (IsSynchronousRemoveHiddenData(call, file.Semantics, names))
                            (CanAwait(call) ? found.Awaited : found.Synchronous).Add(call);
                    }
                }
                Report(run, file.Path, found);
                if (found.Changes)
                    file.Replace((CompilationUnitSyntax)new Rewriter(found).Visit(file.Root));
            }
        });
    }

    // The types are mentioned by the names a file writes, to tell whether it could use the library's method at all.
    private static void Decide(
        CSharpFile file,
        CSharpNames names,
        ref HashSet<string>? mentioned,
        SyntaxToken token,
        Renamed renamed,
        Found found
    )
    {
        bool library = file.Semantics is { } semantics
            ? LibraryMembers.Named(semantics, token)
            : token.Parent switch
            {
                MethodDeclarationSyntax method => Implements(method, renamed, names),
                SimpleNameSyntax name => IsCalledOnStaticClass(name, renamed, names),
                _ => false,
            };
        if (library)
        {
            found.Renamed.Add(token);
            if (
                token.ValueText == RemoveHiddenDataAsync
                && token.Parent is SimpleNameSyntax name
                && Invocation(name) is { ArgumentList.Arguments.Count: 2 } call
            )
                found.Completed.Add(call);
        }
        else if (file.Semantics is null)
        {
            var namesInFile = mentioned ??= file
                .Root.DescendantNodes()
                .OfType<IdentifierNameSyntax>()
                .Select(name => name.Identifier.Text)
                .ToHashSet(StringComparer.Ordinal);
            if (renamed.Declaring.Any(type => namesInFile.Contains(type[(type.LastIndexOf('.') + 1)..])))
                found.NotKnown.Add(token);
        }
    }

    // The call of a method by this name, written with or without what it is called on.
    private static InvocationExpressionSyntax? Invocation(SimpleNameSyntax name)
    {
        ExpressionSyntax invoked =
            name.Parent is MemberAccessExpressionSyntax access && access.Name == name ? access : name;
        return invoked.Parent is InvocationExpressionSyntax call && call.Expression == invoked ? call : null;
    }

    // A method of a type that names the interface in its list of base types.
    private static bool Implements(MethodDeclarationSyntax method, Renamed renamed, CSharpNames names) =>
        method.Parent is TypeDeclarationSyntax { BaseList: { } bases }
        && bases.Types.Any(type => renamed.Interfaces.Any(contract => names.Refers(type.Type, contract)));

    private static bool IsCalledOnStaticClass(SimpleNameSyntax name, Renamed renamed, CSharpNames names) =>
        name.Parent is MemberAccessExpressionSyntax { Parent: InvocationExpressionSyntax } access
        && access.Name == name
        && renamed.Static.Any(type => names.Refers(access.Expression, type));

    // A call of the synchronous RemoveHiddenData of v8, which v9 does not have. The one of v9 takes the same number of
    // arguments once a later migration removes the option, and gives a task. So a call whose value is used, or that
    // passes evaluateRemoveWhenHidden, is v9 code and not this.
    private static bool IsSynchronousRemoveHiddenData(
        InvocationExpressionSyntax call,
        SemanticModel? semantics,
        CSharpNames names
    )
    {
        if (
            call.ArgumentList.Arguments is not [_, var second]
            || !ValueIsUnused(call)
            || second.NameColon?.Name.Identifier.Text == "evaluateRemoveWhenHidden"
            || second.Expression.IsKind(SyntaxKind.TrueLiteralExpression)
            || second.Expression.IsKind(SyntaxKind.FalseLiteralExpression)
        )
            return false;
        if (semantics is not null)
        {
            return call.Expression is SimpleNameSyntax or MemberAccessExpressionSyntax
                && ApiUses.Method(call)?.Identifier.ValueText == RemoveHiddenData
                && AppLibrary.Calls(semantics, call, "LayoutEvaluator", RemoveHiddenData);
        }
        return call.Expression switch
        {
            MemberAccessExpressionSyntax { Name.Identifier.Text: RemoveHiddenData } access => names.Refers(
                access.Expression,
                LayoutEvaluator
            ),
            // A method of the type the call is in is called before one a using static directive imports.
            IdentifierNameSyntax { Identifier.Text: RemoveHiddenData } => ImportsStatically(call, LayoutEvaluator)
                && !call.Ancestors()
                    .OfType<TypeDeclarationSyntax>()
                    .Any(type =>
                        type.Members.OfType<MethodDeclarationSyntax>()
                            .Any(method => method.Identifier.Text == RemoveHiddenData)
                    ),
            _ => false,
        };
    }

    private static bool ValueIsUnused(InvocationExpressionSyntax call) =>
        call.Parent switch
        {
            ExpressionStatementSyntax or LambdaExpressionSyntax => true,
            ArrowExpressionClauseSyntax { Parent: MethodDeclarationSyntax method } => IsVoid(method.ReturnType),
            ArrowExpressionClauseSyntax { Parent: LocalFunctionStatementSyntax function } => IsVoid(
                function.ReturnType
            ),
            _ => false,
        };

    private static bool IsVoid(TypeSyntax type) => type is PredefinedTypeSyntax { Keyword.Text: "void" };

    private static bool ImportsStatically(SyntaxNode at, string type) =>
        CSharpNames
            .UsingsInScope(at)
            .Any(directive =>
                directive.StaticKeyword.IsKind(SyntaxKind.StaticKeyword)
                && directive.Alias is null
                && directive.Name?.ToString().Replace("global::", "", StringComparison.Ordinal) == type
            );

    // Whether awaiting the call keeps the order the code runs in: it is a statement of its own in an async method or
    // function. await does not compile in a lock statement or in unsafe code.
    private static bool CanAwait(InvocationExpressionSyntax call)
    {
        if (call.Parent is not ExpressionStatementSyntax || call.Ancestors().Any(IsUnsafe))
            return false;
        foreach (var ancestor in call.Ancestors())
        {
            switch (ancestor)
            {
                case LockStatementSyntax:
                    return false;
                case LocalFunctionStatementSyntax function:
                    return function.Modifiers.Any(SyntaxKind.AsyncKeyword);
                case AnonymousFunctionExpressionSyntax function:
                    return function.Modifiers.Any(SyntaxKind.AsyncKeyword);
                case AccessorDeclarationSyntax accessor:
                    return accessor.Modifiers.Any(SyntaxKind.AsyncKeyword);
                case MemberDeclarationSyntax member:
                    return member.Modifiers.Any(SyntaxKind.AsyncKeyword);
            }
        }
        return false;
    }

    private static bool IsUnsafe(SyntaxNode node) =>
        node switch
        {
            UnsafeStatementSyntax => true,
            MemberDeclarationSyntax member => member.Modifiers.Any(SyntaxKind.UnsafeKeyword),
            LocalFunctionStatementSyntax function => function.Modifiers.Any(SyntaxKind.UnsafeKeyword),
            _ => false,
        };

    private static void Report(MigrationRun run, AppPath path, Found found)
    {
        foreach (var group in found.Renamed.GroupBy(token => token.ValueText))
        {
            run.Report(
                Finding.Changed(
                    "csharp.rewrite.removeAsyncSuffix",
                    $"Renamed {group.Key} to {_renamed[group.Key].V9} in {path}, as v9 names the method.",
                    [.. group.Select(token => CSharpFile.At(path, token, group.Key))]
                )
            );
        }
        foreach (var call in found.Completed)
        {
            run.Report(
                Finding.Changed(
                    "csharp.rewrite.removeAsyncSuffix",
                    $"Passed evaluateRemoveWhenHidden: false to {RemoveHiddenData} in {path}, as the "
                        + $"{RemoveHiddenDataAsync} of v8 without it did.",
                    [CSharpFile.At(path, call.GetFirstToken(), RemoveHiddenData)]
                )
            );
        }
        foreach (var call in found.Awaited)
        {
            run.Report(
                Finding.Changed(
                    "csharp.rewrite.removeAsyncSuffix",
                    $"Awaited the synchronous {RemoveHiddenData} in {path} and passed evaluateRemoveWhenHidden: false, "
                        + "as it did. v9 has only the async method.",
                    [CSharpFile.At(path, call.GetFirstToken(), RemoveHiddenData)]
                )
            );
        }
        foreach (var call in found.Synchronous)
        {
            run.Report(
                Finding.Manual(
                    "csharp.rewrite.replaceSyncRemoveHiddenData",
                    $"{path} calls the synchronous LayoutEvaluator.RemoveHiddenData(state, rowRemovalOption), which "
                        + "v9 does not have. Await LayoutEvaluator.RemoveHiddenData(state, evaluateRemoveWhenHidden: "
                        + "false) instead. It deletes hidden rows of repeating groups, as RowRemovalOption.DeleteRow "
                        + "did. If the call passed another option, the rows after a hidden row get a lower index, so "
                        + "check code that uses the index of a row.",
                    [CSharpFile.At(path, call.GetFirstToken(), RemoveHiddenData)]
                )
            );
        }
        foreach (var group in found.NotKnown.GroupBy(token => token.ValueText))
        {
            var also =
                group.Key == RemoveHiddenDataAsync ? " and pass evaluateRemoveWhenHidden: false where it had two" : "";
            run.Report(
                Finding.Warning(
                    "csharp.rewrite.checkAsyncSuffix",
                    $"{path} has {group.Key}, which v9 names {_renamed[group.Key].V9} where the app library has it. "
                        + "Without the app's project the upgrade cannot tell whether it is the library's. Rename it "
                        + $"where it is{also}, and leave it where it is the app's own or another library's.",
                    [.. group.Select(token => CSharpFile.At(path, token, group.Key))]
                )
            );
        }
    }

    /// <param name="V9">The name in v9.</param>
    /// <param name="Interfaces">The interfaces of the library that declare the method, by full name.</param>
    /// <param name="Static">The static classes of the library that declare it.</param>
    /// <param name="Types">The other classes of the library that declare it.</param>
    private sealed record Renamed(
        string V9,
        string[]? Interfaces = null,
        string[]? Static = null,
        string[]? Types = null
    )
    {
        public string[] Interfaces { get; } = Interfaces ?? [];
        public string[] Static { get; } = Static ?? [];
        public IEnumerable<string> Declaring => [.. Interfaces, .. Static, .. Types ?? []];
    }

    // What the migration does to one file, found in the tree the file was opened with.
    private sealed class Found
    {
        public HashSet<SyntaxToken> Renamed { get; } = [];
        public List<InvocationExpressionSyntax> Completed { get; } = [];
        public List<InvocationExpressionSyntax> Awaited { get; } = [];
        public List<InvocationExpressionSyntax> Synchronous { get; } = [];
        public List<SyntaxToken> NotKnown { get; } = [];
        public bool Changes => Renamed.Count > 0 || Awaited.Count > 0;
    }

    private sealed class Rewriter(Found found) : CSharpSyntaxRewriter
    {
        public override SyntaxToken VisitToken(SyntaxToken token) =>
            found.Renamed.Contains(token)
                ? SyntaxFactory.Identifier(_renamed[token.ValueText].V9).WithTriviaFrom(token)
                : base.VisitToken(token);

        public override SyntaxNode? VisitInvocationExpression(InvocationExpressionSyntax node)
        {
            if (base.VisitInvocationExpression(node) is not InvocationExpressionSyntax visited)
                return node;
            if (found.Completed.Contains(node))
                return Completed(visited);
            if (!found.Awaited.Contains(node))
                return visited;
            return SyntaxFactory
                .AwaitExpression(
                    SyntaxFactory.Token(SyntaxKind.AwaitKeyword).WithTrailingTrivia(SyntaxFactory.Space),
                    Completed(visited).WithoutLeadingTrivia()
                )
                .WithLeadingTrivia(visited.GetLeadingTrivia());
        }

        // The argument is added as the last one is written, so a call on one line stays on one line, and a call with
        // an argument on each line gets one more line.
        private static InvocationExpressionSyntax Completed(InvocationExpressionSyntax call)
        {
            var arguments = call.ArgumentList.Arguments;
            var last = arguments[^1];
            var separator = arguments.GetSeparator(arguments.SeparatorCount - 1);
            var added = _evaluateRemoveWhenHidden
                .WithLeadingTrivia(last.GetLeadingTrivia())
                .WithTrailingTrivia(last.GetTrailingTrivia());
            return call.WithArgumentList(
                call.ArgumentList.WithArguments(
                    SyntaxFactory.SeparatedList<ArgumentSyntax>(
                        arguments
                            .Replace(last, last.WithoutTrailingTrivia())
                            .GetWithSeparators()
                            .Add(separator)
                            .Add(added)
                    )
                )
            );
        }
    }
}
