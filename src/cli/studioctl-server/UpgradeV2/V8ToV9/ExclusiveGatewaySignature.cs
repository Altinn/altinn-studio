using Altinn.Studio.Cli.UpgradeV2.Forms;
using Altinn.Studio.Common.Domain.App;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Altinn.Studio.Cli.UpgradeV2.V8ToV9;

/// <summary>
/// v9's <c>IProcessExclusiveGateway</c> has only the filter method with an <c>IInstanceDataAccessor</c>. In v8 every app
/// implemented the one without it, which v8 still called from the default of the other. An implementation of the
/// three parameters alone gets the <c>dataAccessor</c> parameter. Beside one of four parameters it is never called
/// again: it is deleted, unless it is the app's own method that the app calls.
/// </summary>
/// <remarks>
/// With the project the compiler says which method implements the member, also through a base class of the app, and
/// which calls are calls of it. Without it, a method is the implementation when its type lists the interface, which
/// the code imports from the app library, and its parameters are written as v8's are, and every call of three
/// arguments to a method of that name may be a call of it. A method that can be overridden is left to a person, since
/// every override has to change with it.
/// </remarks>
internal sealed class ExclusiveGatewaySignature : IMigration
{
    private const string Gateway = "Altinn.App.Core.Features.IProcessExclusiveGateway";
    private const string GatewayType = "IProcessExclusiveGateway";
    private const string Accessor = "Altinn.App.Core.Features.IInstanceDataAccessor";
    private const string AccessorType = "IInstanceDataAccessor";
    private const string Parameter = "dataAccessor";

    // FilterAsync is the name in v8. Filter is the name in v9, of a method an app renamed by hand.
    private static readonly HashSet<string> _methods = new(StringComparer.Ordinal) { "FilterAsync", "Filter" };
    private static readonly string[] _v8Parameters = ["List", "Instance", "ProcessGatewayInformation"];
    private static readonly string[] _v9Parameters = ["List", "Instance", AccessorType, "ProcessGatewayInformation"];

    public string Id => "csharp.exclusiveGatewaySignature";
    public string Name => "IProcessExclusiveGateway signature";
    public string CleanMessage => "No IProcessExclusiveGateway implementations to update";

    public void Define(MigrationBuilder migration)
    {
        var code = migration.Edits(V8Code.Files);
        migration.Runs(run =>
        {
            var files = run.Open(code);
            var found = new Found(run, CSharpNames.Of(files.Select(file => file.Root)));
            new Compiled(files, found).Find();
            new Written(files, found).Find();
            foreach (var file in files)
            {
                if (found.Changes(file) is not { } changes)
                    continue;
                var root = file.Root.TrackNodes(changes.Added.Keys.Concat(changes.Removed));
                foreach (var (method, type) in changes.Added)
                {
                    if (root.GetCurrentNode(method) is { } current)
                        root = root.ReplaceNode(current, WithAccessor(current, type));
                }
                root =
                    root.RemoveNodes(
                        changes.Removed.Select(method => root.GetCurrentNode(method)).OfType<MethodDeclarationSyntax>(),
                        SyntaxRemoveOptions.KeepNoTrivia
                    ) ?? root;
                file.Replace(root);
            }
        });
    }

    /// <summary>The methods of a file that get the parameter, with the type it is written with, and those deleted.</summary>
    private sealed record Changes(
        Dictionary<MethodDeclarationSyntax, TypeSyntax> Added,
        List<MethodDeclarationSyntax> Removed
    );

    /// <summary>A place in a file of the app.</summary>
    private sealed record Place(AppPath Path, int Line);

    /// <summary>What the run decided, and reports.</summary>
    private sealed class Found(MigrationRun run, CSharpNames names)
    {
        private readonly Dictionary<CSharpFile, Changes> _changes = [];

        public Changes? Changes(CSharpFile file) => _changes.GetValueOrDefault(file);

        public void Report(Finding finding) => run.Report(finding);

        // Whether the interface a type lists may be another than the app library's: the app declares a type of that
        // name, or the code does not import it.
        public bool MayBeOtherGateway(TypeSyntax listed) =>
            names.Declares(GatewayType) || !names.Refers(listed, Gateway);

        public void AddAccessor(CSharpFile file, MethodDeclarationSyntax method, IEnumerable<Place> calls)
        {
            var member = Member(method);
            Of(file).Added[method] = TypeNames.Written(Accessor, method, file.Semantics, names);
            Report(
                Finding.Changed(
                    "csharp.rewrite.gateway.addParameter",
                    $"Added the {Parameter} parameter to {member} in {file.Path}, which the v9 {GatewayType} requires. "
                        + "Read instance data through it instead of IDataClient.",
                    [Evidence(file, method)]
                )
            );
            foreach (var call in calls)
            {
                Report(
                    Finding.Manual(
                        "csharp.rewrite.gateway.addArgument",
                        $"{call.Path}:{call.Line} calls {member} with three arguments. Pass an {AccessorType} as the "
                            + "third.",
                        [new Evidence(call.Path, call.Line, member)]
                    )
                );
            }
        }

        // An explicit implementation cannot stay. An implicit one stays as the app's own method while the app calls it.
        public void Retire(CSharpFile file, MethodDeclarationSyntax method, IReadOnlyList<Place> calls)
        {
            var member = Member(method);
            if (method.ExplicitInterfaceSpecifier is null && calls.Count > 0)
            {
                Report(
                    Finding.Warning(
                        "csharp.rewrite.gateway.keepOverload",
                        $"{member} in {file.Path} is not part of the v9 {GatewayType}, which calls the method with the "
                            + $"{AccessorType} {Parameter} parameter. It stays as the app's own method, since the app "
                            + $"calls it at {string.Join(", ", calls.Select(call => $"{call.Path}:{call.Line}"))}.",
                        [
                            Evidence(file, method),
                            .. calls.Select(call => new Evidence(call.Path, call.Line, member)).Distinct(),
                        ]
                    )
                );
                return;
            }

            Of(file).Removed.Add(method);
            Report(
                Finding.Changed(
                    "csharp.rewrite.gateway.removeOverload",
                    $"Removed {member} in {file.Path}. The v9 {GatewayType} has no {method.Identifier.Text} of three "
                        + $"parameters, and calls the one with the {AccessorType} {Parameter} parameter.",
                    [Evidence(file, method)]
                )
            );
            foreach (var call in calls)
                Report(RemovedCall(call, method.Identifier.Text));
        }

        // Whether the parameter can be added to the method without changing other declarations by hand.
        public bool CanAddAccessor(CSharpFile file, MethodDeclarationSyntax method)
        {
            var member = Member(method);
            var (code, message) = method switch
            {
                _ when Overridable(method) => (
                    "csharp.rewrite.gateway.overrides",
                    $"{member} in {file.Path} can be overridden or overrides another. Add the {AccessorType} "
                        + $"{Parameter} parameter that the v9 {GatewayType} requires to every declaration of it."
                ),
                _ when method.Modifiers.Any(SyntaxKind.PartialKeyword) => (
                    "csharp.rewrite.gateway.partial",
                    $"{member} in {file.Path} is a partial method. Add the {AccessorType} {Parameter} parameter that "
                        + $"the v9 {GatewayType} requires to both of its declarations."
                ),
                _ when Uses(method, Parameter) => (
                    "csharp.rewrite.gateway.nameConflict",
                    $"{member} in {file.Path} already uses the name {Parameter}. Add the {AccessorType} parameter that "
                        + $"the v9 {GatewayType} requires with another name, or rename what has that name."
                ),
                _ => ("", ""),
            };
            if (code.Length == 0)
                return true;
            Report(Finding.Manual(code, message, [Evidence(file, method)]));
            return false;
        }

        private Changes Of(CSharpFile file)
        {
            if (!_changes.TryGetValue(file, out var changes))
                _changes[file] = changes = new Changes([], []);
            return changes;
        }

        private static bool Overridable(MethodDeclarationSyntax method) =>
            method.Modifiers.Any(SyntaxKind.VirtualKeyword)
            || method.Modifiers.Any(SyntaxKind.AbstractKeyword)
            || method.Modifiers.Any(SyntaxKind.OverrideKeyword);

        // Whether the name is used anywhere in the method, as a parameter, a local or a member of the type.
        private static bool Uses(MethodDeclarationSyntax method, string name) =>
            method.DescendantTokens().Any(token => token.IsKind(SyntaxKind.IdentifierToken) && token.ValueText == name);
    }

    /// <summary>What the compiler says, in the files the project compiles.</summary>
    private sealed class Compiled
    {
        private readonly Found _found;
        private readonly Dictionary<SyntaxTree, (CSharpFile File, SemanticModel Semantics)> _byTree = [];

        public Compiled(IReadOnlyList<CSharpFile> files, Found found)
        {
            _found = found;
            foreach (var file in files)
            {
                if (file.Semantics is { } semantics)
                    _byTree[file.Root.SyntaxTree] = (file, semantics);
            }
        }

        public void Find()
        {
            var calls = Calls();
            foreach (var (method, at) in calls)
            {
                if (method.ContainingType is { } type && IsGateway(type))
                {
                    foreach (var call in at)
                        _found.Report(RemovedCall(call, method.Name));
                }
            }

            var handled = new HashSet<IMethodSymbol>(SymbolEqualityComparer.Default);
            foreach (var (file, semantics) in _byTree.Values)
            {
                foreach (var declaration in file.Root.DescendantNodes().OfType<TypeDeclarationSyntax>())
                {
                    if (
                        semantics.GetDeclaredSymbol(declaration) is not { } type
                        || type.AllInterfaces.FirstOrDefault(IsGateway) is not { } gateway
                        || FilterOf(gateway, _v8Parameters.Length) is not { } v8Member
                        || type.FindImplementationForInterfaceMember(v8Member) is not IMethodSymbol v8
                        || !handled.Add(v8.OriginalDefinition)
                    )
                        continue;

                    bool withAccessor =
                        FilterOf(gateway, _v9Parameters.Length) is { } v9Member
                        && type.FindImplementationForInterfaceMember(v9Member) is IMethodSymbol implementation
                        && implementation.ContainingType.TypeKind != TypeKind.Interface;
                    var callsOfIt = calls.GetValueOrDefault(v8.OriginalDefinition) ?? [];
                    if (Declaration(v8) is not var (declaring, method))
                    {
                        _found.Report(
                            Finding.Manual(
                                "csharp.rewrite.gateway.external",
                                $"{type.Name} implements the {GatewayType}.{v8.Name} of three parameters through "
                                    + $"{v8.ContainingType.Name}.{v8.Name}, which is not in the code of the app. v9 has "
                                    + $"no such member. Give {type.Name} its own {v8.Name} with the {AccessorType} "
                                    + $"{Parameter} parameter."
                            )
                        );
                        continue;
                    }

                    if (withAccessor)
                        _found.Retire(declaring, method, callsOfIt);
                    else if (_found.CanAddAccessor(declaring, method))
                        _found.AddAccessor(declaring, method, callsOfIt);
                }
            }
        }

        // The calls of each method of three parameters with the name. A nameof counts, since it breaks with the method.
        // A call the app gave a fourth argument binds to no method of three, and is not taken for one.
        private Dictionary<IMethodSymbol, List<Place>> Calls()
        {
            var calls = new Dictionary<IMethodSymbol, List<Place>>(SymbolEqualityComparer.Default);
            foreach (var (file, semantics) in _byTree.Values)
            {
                foreach (var name in file.Root.DescendantNodes().OfType<SimpleNameSyntax>())
                {
                    if (!_methods.Contains(name.Identifier.Text))
                        continue;
                    var info = semantics.GetSymbolInfo(name);
                    if (
                        (info.Symbol ?? info.CandidateSymbols.FirstOrDefault())
                        is not IMethodSymbol { Parameters.Length: 3 } method
                    )
                        continue;
                    if (!calls.TryGetValue(method.OriginalDefinition, out var at))
                        calls[method.OriginalDefinition] = at = [];
                    at.Add(new Place(file.Path, Number(name)));
                }
            }
            return calls;
        }

        private (CSharpFile File, MethodDeclarationSyntax Method)? Declaration(IMethodSymbol method)
        {
            foreach (var reference in method.DeclaringSyntaxReferences)
            {
                if (
                    _byTree.TryGetValue(reference.SyntaxTree, out var file)
                    && file.File.Root.FindNode(reference.Span) is MethodDeclarationSyntax declaration
                )
                    return (file.File, declaration);
            }
            return null;
        }

        private static IMethodSymbol? FilterOf(INamedTypeSymbol gateway, int parameters) =>
            gateway
                .GetMembers()
                .OfType<IMethodSymbol>()
                .FirstOrDefault(member => _methods.Contains(member.Name) && member.Parameters.Length == parameters);

        private static bool IsGateway(INamedTypeSymbol type) =>
            type.ToDisplayString() == Gateway && AppLibrary.Declares(type);
    }

    /// <summary>
    /// What the files say that the project does not compile, which is all of them when it could not be loaded. A type
    /// with the name of the interface that may not be the app library's is left to a person.
    /// </summary>
    private sealed class Written(IReadOnlyList<CSharpFile> files, Found found)
    {
        public void Find()
        {
            var written = files.Where(file => file.Semantics is null).ToList();
            if (written.Count == 0)
                return;
            List<Place> calls =
            [
                .. files.SelectMany(file =>
                    file.Root.DescendantNodes()
                        .OfType<InvocationExpressionSyntax>()
                        .Where(call =>
                            call.ArgumentList.Arguments.Count == _v8Parameters.Length
                            && Invoked(call) is { } name
                            && _methods.Contains(name)
                        )
                        .Select(call => new Place(file.Path, Number(call)))
                ),
            ];
            foreach (var file in written)
            {
                foreach (var type in file.Root.DescendantNodes().OfType<TypeDeclarationSyntax>())
                {
                    var listed = type.BaseList?.Types.Select(baseType => baseType.Type).FirstOrDefault(NamesGateway);
                    var methods = type
                        .Members.OfType<MethodDeclarationSyntax>()
                        .Where(method => _methods.Contains(method.Identifier.Text))
                        .ToList();
                    bool withAccessor = methods.Any(method => Parameters(method, _v9Parameters));
                    foreach (var method in methods)
                    {
                        var gateway =
                            method.ExplicitInterfaceSpecifier?.Name is { } specifier && NamesGateway(specifier)
                                ? specifier
                                : listed;
                        if (gateway is null || !Parameters(method, _v8Parameters))
                            continue;
                        if (found.MayBeOtherGateway(gateway))
                            found.Report(Ambiguous(file, method));
                        else if (withAccessor)
                            found.Retire(file, method, calls);
                        else if (found.CanAddAccessor(file, method))
                            found.AddAccessor(file, method, calls);
                    }
                }
            }
        }

        private static bool NamesGateway(TypeSyntax type) => Simple(type) == GatewayType;

        // Whether the parameters are written with these types, by their names without namespace, in this order.
        private static bool Parameters(MethodDeclarationSyntax method, string[] types) =>
            method.ParameterList.Parameters.Count == types.Length
            && method.ParameterList.Parameters.Zip(types).All(pair => Simple(pair.First.Type) == pair.Second);

        private static string? Invoked(InvocationExpressionSyntax call) =>
            call.Expression switch
            {
                MemberAccessExpressionSyntax access => access.Name.Identifier.Text,
                MemberBindingExpressionSyntax binding => binding.Name.Identifier.Text,
                SimpleNameSyntax name => name.Identifier.Text,
                _ => null,
            };

        private static string? Simple(TypeSyntax? type) =>
            type switch
            {
                SimpleNameSyntax name => name.Identifier.Text,
                QualifiedNameSyntax qualified => qualified.Right.Identifier.Text,
                AliasQualifiedNameSyntax alias => alias.Name.Identifier.Text,
                NullableTypeSyntax nullable => Simple(nullable.ElementType),
                _ => null,
            };

        private static Finding Ambiguous(CSharpFile file, MethodDeclarationSyntax method) =>
            Finding.Manual(
                "csharp.rewrite.gateway.ambiguous",
                $"{Member(method)} in {file.Path} may implement the {GatewayType} of the app library, which cannot be "
                    + $"told without the app's project. If it does, add the {AccessorType} {Parameter} parameter that "
                    + "v9 requires.",
                [Evidence(file, method)]
            );
    }

    private static Finding RemovedCall(Place call, string method) =>
        Finding.Manual(
            "csharp.rewrite.gateway.removedCall",
            $"{call.Path}:{call.Line} calls the {GatewayType}.{method} of three parameters, which v9 removed. Call the "
                + $"one with the {AccessorType} {Parameter} parameter.",
            [new Evidence(call.Path, call.Line, method)]
        );

    // The parameter goes before the third, with that one's indentation. The comma after it ends the line as the comma
    // before it does, so one parameter on each line stays so, and a comment after the second parameter stays there.
    private static MethodDeclarationSyntax WithAccessor(MethodDeclarationSyntax method, TypeSyntax type)
    {
        var parameters = method.ParameterList.Parameters;
        var third = parameters[2];
        var lineBreak = parameters
            .GetSeparator(1)
            .TrailingTrivia.LastOrDefault(trivia => trivia.IsKind(SyntaxKind.EndOfLineTrivia));
        var comma = SyntaxFactory
            .Token(SyntaxKind.CommaToken)
            .WithTrailingTrivia(lineBreak.IsKind(SyntaxKind.EndOfLineTrivia) ? lineBreak : SyntaxFactory.Space);
        var accessor = SyntaxFactory
            .Parameter(SyntaxFactory.Identifier(Parameter))
            .WithType(type.WithTrailingTrivia(SyntaxFactory.Space))
            .WithLeadingTrivia(third.GetLeadingTrivia());
        var list = parameters.GetWithSeparators();
        int at = list.IndexOf(third);
        return method.WithParameterList(
            method.ParameterList.WithParameters(
                SyntaxFactory.SeparatedList<ParameterSyntax>(list.Insert(at, accessor).Insert(at + 1, comma))
            )
        );
    }

    private static string Member(MethodDeclarationSyntax method) =>
        method.Parent is TypeDeclarationSyntax type
            ? $"{type.Identifier.Text}.{method.Identifier.Text}"
            : method.Identifier.Text;

    private static Evidence Evidence(CSharpFile file, MethodDeclarationSyntax method) =>
        new(file.Path, Number(method), Member(method));

    private static int Number(SyntaxNode node) => node.GetLocation().GetLineSpan().StartLinePosition.Line + 1;
}
