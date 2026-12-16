using Altinn.Studio.Cli.UpgradeV2.Forms;
using Altinn.Studio.Common.Domain;
using Altinn.Studio.Common.Domain.App;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Altinn.Studio.Cli.UpgradeV2.V8ToV9;

/// <summary>
/// v9 gives the eFormidling hooks of an app the data accessor of the instance instead of the instance:
/// <c>IEFormidlingMetadata.GenerateEFormidlingMetadata</c> and <c>IEFormidlingReceivers.GetEFormidlingReceivers</c>.
/// The receivers have one method in v9, which also takes the receiver configured on the eFormidling service task, where
/// v8 had one with and one without it. An implementation of the v8 method gets the v9 parameters, and reads the
/// instance into a local of the name the parameter had, so the body is as it was.
/// </summary>
/// <remarks>
/// <para>
/// With the project the compiler says which methods implement the library's interfaces, wherever the interface is
/// listed. Without it a method implements one when its type lists the interface, and the code imports the library's
/// namespace there and declares no interface of that name. A type that lists such a name otherwise is reported.
/// </para>
/// <para>
/// v8 calls the receivers with the receiver configured on the service task, and that method calls the other unless
/// the app implements it. When the app implements both, the one with the receiver is migrated, and the other is no
/// longer called. A partial, virtual, abstract or overriding method changes with other declarations, and a method that
/// has a <c>dataAccessor</c> already would have two. A person changes those, and the calls the app makes to the hooks
/// itself, since those need a data accessor where they have an instance.
/// </para>
/// </remarks>
internal sealed class EFormidlingHookSignatures : IMigration
{
    private const string InterfaceNamespace = "Altinn.App.Core.EFormidling.Interface";
    private const string MetadataInterface = "IEFormidlingMetadata";
    private const string MetadataMethod = "GenerateEFormidlingMetadata";
    private const string ReceiversInterface = "IEFormidlingReceivers";
    private const string ReceiversMethod = "GetEFormidlingReceivers";
    private const string InstanceType = "Instance";
    private const string AccessorNamespace = "Altinn.App.Core.Features";
    private const string AccessorType = "IInstanceDataAccessor";
    private const string Accessor = AccessorNamespace + "." + AccessorType;
    private const string AccessorName = "dataAccessor";
    private const string ReceiverName = "receiverFromConfig";

    private static readonly Dictionary<string, string> _interfaceOf = new(StringComparer.Ordinal)
    {
        [MetadataMethod] = MetadataInterface,
        [ReceiversMethod] = ReceiversInterface,
    };

    public string Id => "csharp.eFormidlingHookSignatures";
    public string Name => "eFormidling metadata and receivers";
    public string CleanMessage => $"No {MetadataInterface} or {ReceiversInterface} implementations to update";

    public void Define(MigrationBuilder migration)
    {
        var code = migration.Edits(V8Code.Files);
        migration.Runs(run =>
        {
            var files = run.Open(code);
            var names = CSharpNames.Of(files.Select(file => file.Root));
            var hooks = new List<Hook>();
            var findings = new List<Finding>();
            Compiled(files, hooks, findings);
            foreach (var file in files.Where(file => file.Semantics is null))
                Written(file, names, hooks, findings);
            WrittenCalls(files, hooks, findings);

            foreach (var hook in hooks)
                findings.Add(Migrated(hook));
            foreach (var finding in findings)
                run.Report(finding);

            foreach (var group in hooks.GroupBy(hook => hook.File))
            {
                var file = group.Key;
                var lineEnding = LineEnding(file.Root);
                var rewritten = group.ToDictionary(
                    hook => hook.Method,
                    hook => Rewritten(hook, AccessorTypeAt(file, hook.Method, names), lineEnding)
                );
                file.Replace(file.Root.ReplaceNodes(rewritten.Keys, (original, _) => rewritten[original]));
            }
        });
    }

    /// <summary>A method to give the v9 parameters.</summary>
    /// <param name="AddsReceiver">The receivers method without the receiver, which gets it.</param>
    /// <param name="Annotated">Whether the receiver is written as nullable, which v9 declares it.</param>
    private sealed record Hook(
        CSharpFile File,
        MethodDeclarationSyntax Method,
        string Interface,
        bool AddsReceiver,
        bool Annotated
    );

    // The implementations the compiler finds, and the calls of them and of the interfaces.
    private static void Compiled(ValueList<CSharpFile> files, List<Hook> hooks, List<Finding> findings)
    {
        var byTree = files.ToDictionary(file => file.Root.SyntaxTree);
        var implementations = new Dictionary<IMethodSymbol, string>(SymbolEqualityComparer.Default);
        foreach (var file in files)
        {
            if (file.Semantics is not { } semantics)
                continue;
            foreach (var declaration in file.Root.DescendantNodes().OfType<TypeDeclarationSyntax>())
            {
                if (semantics.GetDeclaredSymbol(declaration) is not { } type)
                    continue;
                foreach (var member in type.AllInterfaces.Where(IsHookInterface).SelectMany(V8Members))
                {
                    // The receivers method with the receiver has a body in the v8 interface, which implements itself.
                    if (
                        type.FindImplementationForInterfaceMember(member) is IMethodSymbol implementation
                        && implementation.ContainingType.TypeKind != TypeKind.Interface
                    )
                        implementations.TryAdd(implementation.OriginalDefinition, member.ContainingType.Name);
                }
            }
        }

        var migrated = new HashSet<IMethodSymbol>(SymbolEqualityComparer.Default);
        foreach (var (implementation, contract) in implementations)
        {
            var declared = implementation
                .DeclaringSyntaxReferences.Select(reference =>
                    byTree.TryGetValue(reference.SyntaxTree, out var file)
                    && file.Root.FindNode(reference.Span) is MethodDeclarationSyntax method
                        ? (file, method)
                        : default
                )
                .FirstOrDefault(found => found.file is not null);
            if (declared.file is not { } file)
            {
                // The library's own receivers are internal to v9, and the check of removed APIs reports them.
                if (!AppLibrary.Declares(implementation))
                    findings.Add(External(implementation, contract));
                continue;
            }

            var method = declared.method;
            bool withoutReceiver = contract == ReceiversInterface && implementation.Parameters.Length == 1;
            if (withoutReceiver && HasReceiversWithReceiver(implementation.ContainingType, implementations))
            {
                findings.Add(NoLongerCalled(file, method));
                continue;
            }
            if (Blocked(file, method, contract) is { } blocked)
            {
                findings.Add(blocked);
                continue;
            }
            bool annotated = file.Semantics?.GetNullableContext(method.SpanStart).AnnotationsEnabled() == true;
            hooks.Add(new Hook(file, method, contract, withoutReceiver, annotated));
            migrated.Add(implementation);
        }

        foreach (var file in files)
        {
            if (file.Semantics is not { } semantics)
                continue;
            foreach (var name in file.Root.DescendantNodes().OfType<SimpleNameSyntax>())
            {
                if (!_interfaceOf.TryGetValue(name.Identifier.ValueText, out var contract))
                    continue;
                if (Use(name) is not { } use)
                    continue;
                if (
                    semantics.GetSymbolInfo(use).Symbol is IMethodSymbol called
                    && (
                        migrated.Contains(called.OriginalDefinition)
                        || (
                            IsHookInterface(called.ContainingType)
                            && V8Members(called.ContainingType)
                                .Contains(called.OriginalDefinition, SymbolEqualityComparer.Default)
                        )
                    )
                )
                    findings.Add(Call(file, use, name.Identifier.ValueText, contract));
            }
        }
    }

    private static bool IsHookInterface(INamedTypeSymbol type) =>
        type.Name is MetadataInterface or ReceiversInterface
        && type.ContainingNamespace.ToDisplayString() == InterfaceNamespace
        && AppLibrary.Declares(type);

    // The methods of the interface as v8 has them, with the instance first.
    private static IEnumerable<IMethodSymbol> V8Members(INamedTypeSymbol contract) =>
        contract
            .GetMembers()
            .OfType<IMethodSymbol>()
            .Where(member =>
                _interfaceOf.ContainsKey(member.Name) && member.Parameters is [{ Type.Name: InstanceType }, ..]
            );

    // The other overload of IEFormidlingReceivers on the type: either the v8 implementation the compiler found, or
    // the already-migrated v9 signature, so that a second run does not migrate the single-parameter overload into a
    // second copy of it.
    private static bool HasReceiversWithReceiver(
        INamedTypeSymbol type,
        Dictionary<IMethodSymbol, string> implementations
    ) =>
        implementations.Any(pair =>
            pair.Value == ReceiversInterface
            && pair.Key.Parameters.Length == 2
            && SymbolEqualityComparer.Default.Equals(pair.Key.ContainingType, type)
        ) || type.GetMembers().OfType<IMethodSymbol>().Any(IsMigratedReceivers);

    private static bool IsMigratedReceivers(IMethodSymbol method) =>
        !method.IsStatic
        && (
            (method.DeclaredAccessibility == Accessibility.Public && method.Name == ReceiversMethod)
            || (
                method.MethodKind == MethodKind.ExplicitInterfaceImplementation
                && method.Name.EndsWith(ReceiversInterface + "." + ReceiversMethod, StringComparison.Ordinal)
            )
        )
        && method.Parameters is [var first, var second]
        && first.Type.Name == AccessorType
        && (AppLibrary.Declares(first.Type) || first.Type.TypeKind == TypeKind.Error)
        && second.Type.SpecialType == SpecialType.System_String;

    // The expression a method is used through, or none for an operand of nameof, which compiles whatever the
    // parameters are.
    private static ExpressionSyntax? Use(SimpleNameSyntax name)
    {
        ExpressionSyntax use = name.Parent switch
        {
            MemberAccessExpressionSyntax access when access.Name == name => access,
            MemberBindingExpressionSyntax binding when binding.Name == name => binding,
            _ => name,
        };
        return use.Ancestors()
            .OfType<InvocationExpressionSyntax>()
            .Any(call => call.Expression is IdentifierNameSyntax { Identifier.ValueText: "nameof" })
            ? null
            : use;
    }

    // The implementations a file without the project shows: methods with the v8 parameters, of types that list the
    // interface, or that name it in front of the method.
    private static void Written(CSharpFile file, CSharpNames names, List<Hook> hooks, List<Finding> findings)
    {
        foreach (var type in file.Root.DescendantNodes().OfType<TypeDeclarationSyntax>())
        {
            var listed = (type.BaseList?.Types ?? default).Select(listed => listed.Type).ToList();
            bool withReceiver = type.Members.OfType<MethodDeclarationSyntax>().Any(IsReceiversWithReceiver);
            foreach (var method in type.Members.OfType<MethodDeclarationSyntax>())
            {
                if (
                    !_interfaceOf.TryGetValue(method.Identifier.ValueText, out var contract)
                    || !HasV8Parameters(method)
                    || method.Modifiers.Any(SyntaxKind.StaticKeyword)
                    || (method.ExplicitInterfaceSpecifier is null && !method.Modifiers.Any(SyntaxKind.PublicKeyword))
                )
                    continue;
                var written = method.ExplicitInterfaceSpecifier is { } specifier
                    ? [specifier.Name]
                    : listed.Where(name => Simple(name) == contract).ToList();
                if (written.Count == 0)
                    continue;

                bool withoutReceiver = contract == ReceiversInterface && method.ParameterList.Parameters.Count == 1;
                if (withoutReceiver && withReceiver)
                    findings.Add(NoLongerCalled(file, method));
                else if (!written.Any(name => names.Refers(name, InterfaceNamespace + "." + contract)))
                    findings.Add(NotKnown(file, method, contract));
                else if (Blocked(file, method, contract) is { } blocked)
                    findings.Add(blocked);
                else
                    hooks.Add(
                        new Hook(file, method, contract, withoutReceiver, AnnotatedByDirective(file.Root, method))
                    );
            }
        }
    }

    // A method that implements the two-parameter receivers overload, in its v8 or already-migrated v9 signature.
    private static bool IsReceiversWithReceiver(MethodDeclarationSyntax method) =>
        method.Identifier.ValueText == ReceiversMethod
        && !method.Modifiers.Any(SyntaxKind.StaticKeyword)
        && (
            method.ExplicitInterfaceSpecifier is { } specifier
                ? Simple(specifier.Name) == ReceiversInterface
                : method.Modifiers.Any(SyntaxKind.PublicKeyword)
        )
        && method.ParameterList.Parameters is [var first, var second]
        && Simple(first.Type) is InstanceType or AccessorType
        && Simple(second.Type) is "string" or "String";

    // The instance alone, or for the receivers the instance and the receiver.
    private static bool HasV8Parameters(MethodDeclarationSyntax method) =>
        method.ParameterList.Parameters switch
        {
            [var instance] => Simple(instance.Type) == InstanceType,
            [var instance, var receiver] => method.Identifier.ValueText == ReceiversMethod
                && Simple(instance.Type) == InstanceType
                && Simple(receiver.Type) is "string" or "String",
            _ => false,
        };

    // Without the project, the calls in the files of a method migrated with the number of arguments it had.
    private static void WrittenCalls(ValueList<CSharpFile> files, List<Hook> hooks, List<Finding> findings)
    {
        var migrated = hooks
            .Select(hook => (hook.Method.Identifier.ValueText, hook.Method.ParameterList.Parameters.Count))
            .ToHashSet();
        if (migrated.Count == 0)
            return;
        foreach (var file in files.Where(file => file.Semantics is null))
        {
            foreach (var call in file.Root.DescendantNodes().OfType<InvocationExpressionSyntax>())
            {
                var name = call.Expression switch
                {
                    MemberAccessExpressionSyntax access => access.Name,
                    MemberBindingExpressionSyntax binding => binding.Name,
                    SimpleNameSyntax simple => simple,
                    _ => null,
                };
                if (
                    name is not null
                    && migrated.Contains((name.Identifier.ValueText, call.ArgumentList.Arguments.Count))
                )
                    findings.Add(
                        Call(file, call.Expression, name.Identifier.ValueText, _interfaceOf[name.Identifier.ValueText])
                    );
            }
        }
    }

    // Why a method is left for a person, or none.
    private static Finding? Blocked(CSharpFile file, MethodDeclarationSyntax method, string contract)
    {
        var (code, why) = Hindrance(method);
        if (code is null)
            return null;
        return Finding.Manual(
            code,
            $"{Member(method)} in {file.Path} {why}, so it was not changed. v9's {contract} gives it "
                + $"{Accessor} {AccessorName} instead of the instance. Change the parameter, and read the instance from "
                + $"{AccessorName}.Instance.",
            [Evidence(file, method)]
        );
    }

    private static (string? Code, string? Why) Hindrance(MethodDeclarationSyntax method)
    {
        if (method.Modifiers.Any(SyntaxKind.PartialKeyword))
            return ("csharp.rewrite.hook.partial", "is partial, and its other declaration changes with it");
        if (
            method.Modifiers.Any(SyntaxKind.VirtualKeyword)
            || method.Modifiers.Any(SyntaxKind.AbstractKeyword)
            || method.Modifiers.Any(SyntaxKind.OverrideKeyword)
        )
            return (
                "csharp.rewrite.hook.overrides",
                "is virtual, abstract or an override, and the methods it overrides or is overridden by change with it"
            );
        if (
            method
                .DescendantTokens()
                .Any(token => token.IsKind(SyntaxKind.IdentifierToken) && token.ValueText == AccessorName)
        )
            return ("csharp.rewrite.hook.nameConflict", $"has a {AccessorName} already");
        return (null, null);
    }

    // Whether a #nullable directive before the method enables annotations. The project's default is not known
    // without the project, and a parameter written without them only gives a warning where they are enabled.
    private static bool AnnotatedByDirective(CompilationUnitSyntax root, MethodDeclarationSyntax method) =>
        root.DescendantNodes(descendIntoTrivia: true)
            .OfType<NullableDirectiveTriviaSyntax>()
            .LastOrDefault(directive =>
                directive.SpanStart < method.SpanStart
                && (
                    directive.TargetToken.IsKind(SyntaxKind.None)
                    || directive.TargetToken.IsKind(SyntaxKind.AnnotationsKeyword)
                )
            )
            ?.SettingToken.IsKind(SyntaxKind.EnableKeyword) == true;

    private static TypeSyntax AccessorTypeAt(CSharpFile file, MethodDeclarationSyntax method, CSharpNames names) =>
        TypeNames.Written(Accessor, method, file.Semantics, names);

    // The method with the data accessor first, the receiver after it where it had none, and the instance read into a
    // local of the name the parameter had where the body uses that name.
    private static MethodDeclarationSyntax Rewritten(Hook hook, TypeSyntax accessorType, string lineEnding)
    {
        var method = hook.Method;
        var instance = method.ParameterList.Parameters[0];
        if (instance.Identifier.ValueText != "_" && Uses(method, instance.Identifier.ValueText))
            method = WithInstance(method, instance.Identifier.Text, lineEnding);

        var parameters = method.ParameterList;
        var accessor = parameters
            .Parameters[0]
            .WithType(instance.Type is { } type ? accessorType.WithTriviaFrom(type) : accessorType)
            .WithIdentifier(SyntaxFactory.Identifier(AccessorName).WithTriviaFrom(instance.Identifier));
        parameters = parameters.ReplaceNode(parameters.Parameters[0], accessor);
        if (hook.AddsReceiver)
        {
            parameters = parameters.AddParameters(
                SyntaxFactory
                    .Parameter(SyntaxFactory.Identifier(ReceiverName))
                    .WithType(
                        SyntaxFactory
                            .ParseTypeName(ReceiverType(hook.Annotated))
                            .WithTrailingTrivia(SyntaxFactory.Space)
                    )
                    .WithLeadingTrivia(SyntaxFactory.Space)
            );
        }
        return method.WithParameterList(parameters);
    }

    private static string ReceiverType(bool annotated) => annotated ? "string?" : "string";

    private static bool Uses(MethodDeclarationSyntax method, string name) =>
        ((SyntaxNode?)method.Body ?? method.ExpressionBody) is { } body
        && body.DescendantTokens().Any(token => token.IsKind(SyntaxKind.IdentifierToken) && token.ValueText == name);

    // The method with var {name} = dataAccessor.Instance; first. An expression body becomes a block that declares the
    // local and then returns or throws the expression.
    private static MethodDeclarationSyntax WithInstance(MethodDeclarationSyntax method, string name, string lineEnding)
    {
        var local = SyntaxFactory.ParseStatement($"var {name} = {AccessorName}.Instance;");
        if (method.Body is { Statements: [var first, ..] } body)
        {
            var indentation = first
                .GetLeadingTrivia()
                .LastOrDefault(trivia => trivia.IsKind(SyntaxKind.WhitespaceTrivia));
            bool ownLine =
                body.OpenBraceToken.TrailingTrivia.Any(SyntaxKind.EndOfLineTrivia)
                || first.GetLeadingTrivia().Any(SyntaxKind.EndOfLineTrivia);
            local = local
                .WithLeadingTrivia(
                    indentation == default ? SyntaxFactory.TriviaList() : SyntaxFactory.TriviaList(indentation)
                )
                .WithTrailingTrivia(
                    ownLine ? SyntaxFactory.TriviaList(SyntaxFactory.EndOfLine(lineEnding)) : SyntaxFactory.TriviaList()
                );
            return method.WithBody(body.WithStatements(body.Statements.Insert(0, local)));
        }
        if (method.ExpressionBody is not { } arrow)
            return method;

        string outer = Indentation(method);
        string inner = outer + (outer.Contains('\t', StringComparison.Ordinal) ? "\t" : "    ");
        var semicolon = SyntaxFactory.Token(SyntaxKind.SemicolonToken);
        StatementSyntax result = arrow.Expression is ThrowExpressionSyntax thrown
            ? SyntaxFactory.ThrowStatement(
                SyntaxFactory.Token(SyntaxKind.ThrowKeyword).WithTrailingTrivia(SyntaxFactory.Space),
                thrown.Expression.WithoutLeadingTrivia(),
                semicolon
            )
            : SyntaxFactory.ReturnStatement(
                SyntaxFactory.Token(SyntaxKind.ReturnKeyword).WithTrailingTrivia(SyntaxFactory.Space),
                arrow.Expression.WithoutLeadingTrivia(),
                semicolon
            );
        var block = SyntaxFactory.Block(
            SyntaxFactory.Token(
                [SyntaxFactory.EndOfLine(lineEnding), SyntaxFactory.Whitespace(outer)],
                SyntaxKind.OpenBraceToken,
                [SyntaxFactory.EndOfLine(lineEnding)]
            ),
            SyntaxFactory.List(
                new[] { local, result }.Select(statement =>
                    statement
                        .WithLeadingTrivia(SyntaxFactory.Whitespace(inner))
                        .WithTrailingTrivia(SyntaxFactory.EndOfLine(lineEnding))
                )
            ),
            SyntaxFactory.Token(
                [SyntaxFactory.Whitespace(outer)],
                SyntaxKind.CloseBraceToken,
                method.SemicolonToken.TrailingTrivia
            )
        );

        // The block starts on a line of its own, so what separated the parameters from the arrow goes.
        var beforeArrow = arrow.ArrowToken.GetPreviousToken();
        var trimmed = method.ReplaceToken(
            beforeArrow,
            beforeArrow.WithTrailingTrivia(
                beforeArrow
                    .TrailingTrivia.Reverse()
                    .SkipWhile(trivia =>
                        trivia.IsKind(SyntaxKind.WhitespaceTrivia) || trivia.IsKind(SyntaxKind.EndOfLineTrivia)
                    )
                    .Reverse()
            )
        );
        return trimmed.WithExpressionBody(null).WithSemicolonToken(default).WithBody(block);
    }

    // The whitespace the line of the method starts with.
    private static string Indentation(MethodDeclarationSyntax method) =>
        method
            .GetLeadingTrivia()
            .Reverse()
            .TakeWhile(trivia => !trivia.IsKind(SyntaxKind.EndOfLineTrivia))
            .LastOrDefault(trivia => trivia.IsKind(SyntaxKind.WhitespaceTrivia))
            .ToString();

    // The line ending of the file, so that a line put in ends as the lines around it.
    private static string LineEnding(CompilationUnitSyntax root) =>
        root.DescendantTrivia().FirstOrDefault(trivia => trivia.IsKind(SyntaxKind.EndOfLineTrivia)).ToString()
            is { Length: > 0 } ending
            ? ending
            : "\n";

    private static string? Simple(TypeSyntax? type) =>
        type switch
        {
            IdentifierNameSyntax identifier => identifier.Identifier.Text,
            GenericNameSyntax generic => generic.Identifier.Text,
            QualifiedNameSyntax qualified => qualified.Right.Identifier.Text,
            AliasQualifiedNameSyntax alias => alias.Name.Identifier.Text,
            PredefinedTypeSyntax predefined => predefined.Keyword.Text,
            NullableTypeSyntax nullable => Simple(nullable.ElementType),
            _ => null,
        };

    private static string Member(MethodDeclarationSyntax method) =>
        method.Parent is TypeDeclarationSyntax type
            ? $"{type.Identifier.Text}.{method.Identifier.Text}"
            : method.Identifier.Text;

    private static Evidence Evidence(CSharpFile file, SyntaxNode node) =>
        new(
            file.Path,
            node.GetLocation().GetLineSpan().StartLinePosition.Line + 1,
            node switch
            {
                MethodDeclarationSyntax method => Member(method),
                _ => node.ToString(),
            }
        );

    private static Finding Migrated(Hook hook)
    {
        string parameters = hook.AddsReceiver
            ? $"{Accessor} {AccessorName}, {ReceiverType(hook.Annotated)} {ReceiverName}"
            : $"{Accessor} {AccessorName}";
        string receiver = hook.AddsReceiver
            ? $" Check whether it should use {ReceiverName}, the receiver configured on the eFormidling service task."
            : "";
        return Finding.Changed(
            hook.AddsReceiver ? "csharp.rewrite.hook.addReceiver" : "csharp.rewrite.hook.useAccessor",
            $"Gave {Member(hook.Method)} in {hook.File.Path} the parameters ({parameters}) of v9's {hook.Interface}. "
                + $"It reads the instance from {AccessorName}.Instance.{receiver}",
            [Evidence(hook.File, hook.Method)]
        );
    }

    private static Finding NoLongerCalled(CSharpFile file, MethodDeclarationSyntax method) =>
        Finding.Warning(
            "csharp.rewrite.hook.unusedOverload",
            $"{Member(method)} in {file.Path} is no longer called. v9's {ReceiversInterface} has only the method with "
                + $"{ReceiverName}, which the app implements too. Remove this one unless the app calls it itself.",
            [Evidence(file, method)]
        );

    private static Finding NotKnown(CSharpFile file, MethodDeclarationSyntax method, string contract) =>
        Finding.Manual(
            "csharp.rewrite.hook.ambiguous",
            $"{Member(method)} in {file.Path} may implement {contract} of the app library. Without the app's project "
                + $"the upgrade cannot tell. If it does, change its first parameter to {Accessor} {AccessorName} and read "
                + $"the instance from {AccessorName}.Instance.",
            [Evidence(file, method)]
        );

    private static Finding External(IMethodSymbol implementation, string contract) =>
        Finding.Manual(
            "csharp.rewrite.hook.external",
            $"{implementation.ContainingType.Name}.{implementation.Name} implements {contract} outside the code of the "
                + $"app, and could not be changed. v9 gives the method {Accessor} {AccessorName} instead of the instance."
        );

    private static Finding Call(CSharpFile file, SyntaxNode call, string method, string contract) =>
        Finding.Manual(
            "csharp.rewrite.hook.call",
            $"{file.Path} calls {method}, which takes {Accessor} instead of the instance in v9's {contract}. Change "
                + "the call.",
            [new Evidence(file.Path, call.GetLocation().GetLineSpan().StartLinePosition.Line + 1, method)]
        );
}
