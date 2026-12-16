using Altinn.Studio.Cli.UpgradeV2.Forms;
using Altinn.Studio.Common.Domain;
using Altinn.Studio.Common.Domain.App;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Altinn.Studio.Cli.UpgradeV2.V8ToV9;

/// <summary>
/// The payment interfaces an app implements end in a <c>CancellationToken cancellationToken = default</c> in v9:
/// <c>StartPayment</c>, <c>TerminatePayment</c> and <c>GetPaymentStatus</c> of <c>IPaymentProcessor</c>, and
/// <c>CalculateOrderDetails</c> of <c>IOrderDetailsCalculator</c>. An implementation without it does not implement v9's
/// interface, so it gets the parameter. Calls of it compile as they are.
/// </summary>
/// <remarks>
/// With the project the compiler says which method implements the member, and the methods it overrides and that
/// override it change with it. Without it, a method is the implementation when its type lists the interface, which the
/// code imports from the app library, and its parameters are written as v8's are. Overrides cannot be found then, and
/// are left to a person. So are a method that also implements an interface that did not change, a partial method, a
/// method used as a delegate, and one that already uses the name of the parameter.
/// </remarks>
internal sealed class CancellationTokenParameters : IMigration
{
    private const string Token = "System.Threading.CancellationToken";
    private const string TokenType = "CancellationToken";
    private const string Parameter = "cancellationToken";

    /// <summary>An interface that changed, with the types of the parameters of each of its methods in v8.</summary>
    private sealed record Changed(string Namespace, string Name, Dictionary<string, string[]> Methods)
    {
        public string FullName => Namespace + "." + Name;
    }

    private static readonly Changed[] _changed =
    [
        new(
            "Altinn.App.Core.Features.Payment.Processors",
            "IPaymentProcessor",
            new(StringComparer.Ordinal)
            {
                ["StartPayment"] = ["Instance", "OrderDetails", "string"],
                ["TerminatePayment"] = ["Instance", "PaymentInformation"],
                ["GetPaymentStatus"] = ["Instance", "string", "decimal", "string"],
            }
        ),
        new(
            "Altinn.App.Core.Features.Payment",
            "IOrderDetailsCalculator",
            new(StringComparer.Ordinal) { ["CalculateOrderDetails"] = ["Instance", "string"] }
        ),
    ];

    // The names of the methods are not shared between the interfaces.
    private static readonly Dictionary<string, string[]> _v8Methods = _changed
        .SelectMany(changed => changed.Methods)
        .ToDictionary(method => method.Key, method => method.Value, StringComparer.Ordinal);

    public string Id => "csharp.cancellationTokenParameters";
    public string Name => "CancellationToken parameters";
    public string CleanMessage => "No IOrderDetailsCalculator or IPaymentProcessor implementations to update";

    public void Define(MigrationBuilder migration)
    {
        var code = migration.Edits(V8Code.Files);
        migration.Runs(run =>
        {
            var files = run.Open(code);
            var names = CSharpNames.Of(files.Select(file => file.Root));
            var found = new Found(run, names);
            new Compiled(files, found).Find();
            new Written(files, found, names).Find();
            foreach (var file in files)
            {
                if (found.Changes(file) is not { } changes)
                    continue;
                file.Replace(
                    file.Root.ReplaceNodes(
                        changes.Keys,
                        (original, rewritten) => WithToken(rewritten, changes[original])
                    )
                );
            }
        });
    }

    /// <summary>A place in a file of the app.</summary>
    private sealed record Place(AppPath Path, int Line);

    /// <summary>What the run decided, and reports.</summary>
    private sealed class Found(MigrationRun run, CSharpNames names)
    {
        // The methods of each file that get the parameter, with the type it is written with.
        private readonly Dictionary<CSharpFile, Dictionary<MethodDeclarationSyntax, TypeSyntax>> _changes = [];

        public Dictionary<MethodDeclarationSyntax, TypeSyntax>? Changes(CSharpFile file) =>
            _changes.GetValueOrDefault(file);

        public void Report(Finding finding) => run.Report(finding);

        public void Manual(string what, string message, ValueList<Evidence> evidence) =>
            Report(Finding.Manual("csharp.rewrite.cancellation." + what, message, evidence));

        public void AddToken(CSharpFile file, MethodDeclarationSyntax method, string @interface)
        {
            if (!_changes.TryGetValue(file, out var changes))
                _changes[file] = changes = [];
            changes[method] = TypeNames.Written(Token, method, file.Semantics, names);
            Report(
                Finding.Changed(
                    "csharp.rewrite.cancellation.addParameter",
                    $"Added the {Parameter} parameter to {Member(method)} in {file.Path}, which the v9 {@interface} "
                        + "requires. Pass it on to the calls the method makes that can be cancelled, such as HTTP "
                        + "requests and lookups of data.",
                    [Evidence(file, method)]
                )
            );
        }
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
            // The implementations of v8's members. A method that has the token implements none, so a second run
            // finds nothing to change.
            var implementations = new List<(IMethodSymbol Method, IMethodSymbol Member)>();
            // The implementations that also implement a member of an interface that did not change, with that member.
            var shared = new Dictionary<IMethodSymbol, IMethodSymbol>(SymbolEqualityComparer.Default);
            // The overrides the app declares, by the method they override.
            var overrides = new Dictionary<IMethodSymbol, List<IMethodSymbol>>(SymbolEqualityComparer.Default);
            foreach (var (file, semantics) in _byTree.Values)
            {
                foreach (var declaration in file.Root.DescendantNodes().OfType<TypeDeclarationSyntax>())
                {
                    if (semantics.GetDeclaredSymbol(declaration) is not { } type)
                        continue;
                    foreach (var @interface in type.AllInterfaces)
                    {
                        bool changed = IsChanged(@interface);
                        foreach (var member in @interface.GetMembers().OfType<IMethodSymbol>())
                        {
                            if (
                                !_v8Methods.ContainsKey(member.Name)
                                || type.FindImplementationForInterfaceMember(member) is not IMethodSymbol method
                            )
                                continue;
                            if (changed)
                                implementations.Add((method, member));
                            else
                                shared.TryAdd(method, member);
                        }
                    }
                }
                foreach (var declaration in file.Root.DescendantNodes().OfType<MethodDeclarationSyntax>())
                {
                    if (semantics.GetDeclaredSymbol(declaration) is not { OverriddenMethod: { } overridden } method)
                        continue;
                    if (!overrides.TryGetValue(overridden, out var those))
                        overrides[overridden] = those = [];
                    those.Add(method);
                }
            }

            var delegates = Delegates();
            var handled = new HashSet<IMethodSymbol>(SymbolEqualityComparer.Default);
            foreach (var (implementation, member) in implementations)
            {
                // A method is decided once, with the family it is in.
                if (handled.Contains(implementation))
                    continue;
                var family = Family(implementation, overrides);
                handled.UnionWith(family);
                Decide(implementation, member, family, delegates, shared);
            }
        }

        private void Decide(
            IMethodSymbol implementation,
            IMethodSymbol member,
            List<IMethodSymbol> family,
            Dictionary<IMethodSymbol, Place> delegates,
            Dictionary<IMethodSymbol, IMethodSymbol> shared
        )
        {
            var @interface = member.ContainingType.Name;
            var declarations = family.Select(Declaration).ToList();
            var own = declarations[0];
            var name = own is var (_, method)
                ? Member(method)
                : $"{implementation.ContainingType.Name}.{implementation.Name}";
            var where = own is var (file, _) ? $"{name} in {file.Path}" : name;
            ValueList<Evidence> evidence = own is var (at, declared) ? [Evidence(at, declared)] : [];

            if (
                family
                    .Append(member)
                    .Select(m => delegates.GetValueOrDefault(m.OriginalDefinition))
                    .OfType<Place>()
                    .FirstOrDefault() is
                { } use
            )
            {
                _found.Manual(
                    "methodGroup",
                    $"{where} is used as a delegate at {use.Path}:{use.Line}. Adding the {TokenType} {Parameter} "
                        + $"parameter that the v9 {@interface} requires would break that use. Change the method, its "
                        + "overrides and the use together.",
                    [.. evidence, .. new[] { new Evidence(use.Path, use.Line, name) }.Except(evidence)]
                );
                return;
            }
            if (family.Select(shared.GetValueOrDefault).OfType<IMethodSymbol>().FirstOrDefault() is { } other)
            {
                _found.Manual(
                    "sharedMember",
                    $"{where} also implements {other.ContainingType.Name}.{other.Name}, which v9 did not change. Adding "
                        + $"the {TokenType} {Parameter} parameter that the v9 {@interface} requires would break that "
                        + "interface. Add it to both, or implement them with two methods.",
                    evidence
                );
                return;
            }
            if (family.Any(m => m.IsPartialDefinition || m.PartialDefinitionPart is not null))
            {
                _found.Manual(
                    "partial",
                    $"{where} is a partial method. Add the {TokenType} {Parameter} parameter that the v9 {@interface} "
                        + "requires to both of its declarations.",
                    evidence
                );
                return;
            }
            if (declarations.IndexOf(null) is var missing and >= 0)
            {
                var outside = family[missing];
                _found.Manual(
                    "external",
                    $"{where} implements the v9 {@interface} through {outside.ContainingType.Name}.{outside.Name}, which "
                        + $"is not in the code of the app. Give it its own implementation with the {TokenType} "
                        + $"{Parameter} parameter.",
                    evidence
                );
                return;
            }
            // Every declaration of the family changes, or none, so that their signatures stay the same.
            var present = declarations.OfType<(CSharpFile File, MethodDeclarationSyntax Method)>().ToList();
            if (present.Select(declaration => declaration.Method).FirstOrDefault(Uses) is { } named)
            {
                _found.Manual(
                    "familyNameConflict",
                    $"{where} already uses the name {Parameter}"
                        + (named == own?.Method ? "" : $" in {Member(named)}")
                        + $". Add the {TokenType} parameter that the v9 {@interface} requires to every declaration of "
                        + "it with another name, or rename what has that name.",
                    evidence
                );
                return;
            }
            foreach (var (declaring, declaration) in present)
                _found.AddToken(declaring, declaration, @interface);
        }

        // The methods with a name of a changed method that the app uses as a delegate, with where it first does.
        private Dictionary<IMethodSymbol, Place> Delegates()
        {
            var uses = new Dictionary<IMethodSymbol, Place>(SymbolEqualityComparer.Default);
            foreach (var (file, semantics) in _byTree.Values)
            {
                foreach (var name in file.Root.DescendantNodes().OfType<SimpleNameSyntax>())
                {
                    if (
                        _v8Methods.ContainsKey(name.Identifier.Text)
                        && AsDelegate(name) is { } expression
                        && semantics.GetSymbolInfo(expression).Symbol is IMethodSymbol method
                    )
                        uses.TryAdd(method.OriginalDefinition, new Place(file.Path, Number(expression)));
                }
            }
            return uses;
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

        // The method, the methods it overrides, and every override of those, the method first. Their signatures change
        // together.
        private static List<IMethodSymbol> Family(
            IMethodSymbol method,
            Dictionary<IMethodSymbol, List<IMethodSymbol>> overrides
        )
        {
            var family = new List<IMethodSymbol>();
            for (var overridden = method; overridden is not null; overridden = overridden.OverriddenMethod)
                family.Add(overridden);
            for (int index = 0; index < family.Count; index++)
            {
                foreach (var derived in overrides.GetValueOrDefault(family[index]) ?? [])
                {
                    if (!family.Contains(derived, SymbolEqualityComparer.Default))
                        family.Add(derived);
                }
            }
            return family;
        }

        private static bool IsChanged(INamedTypeSymbol type) =>
            AppLibrary.Declares(type) && _changed.Any(changed => type.ToDisplayString() == changed.FullName);
    }

    /// <summary>
    /// What the files say that the project does not compile, which is all of them when it could not be loaded. A type
    /// with the name of an interface that may not be the app library's is left to a person.
    /// </summary>
    private sealed class Written(IReadOnlyList<CSharpFile> files, Found found, CSharpNames names)
    {
        public void Find()
        {
            var written = files.Where(file => file.Semantics is null).ToList();
            if (written.Count == 0)
                return;
            var interfaces = files
                .SelectMany(file => file.Root.DescendantNodes().OfType<InterfaceDeclarationSyntax>())
                .ToList();
            var delegates = files
                .SelectMany(file => file.Root.DescendantNodes().OfType<SimpleNameSyntax>())
                .Where(name => _v8Methods.ContainsKey(name.Identifier.Text) && AsDelegate(name) is not null)
                .Select(name => name.Identifier.Text)
                .ToHashSet(StringComparer.Ordinal);
            foreach (var file in written)
            {
                foreach (var type in file.Root.DescendantNodes().OfType<TypeDeclarationSyntax>())
                {
                    var listed = type.BaseList?.Types.Select(baseType => baseType.Type).ToList() ?? [];
                    foreach (var method in type.Members.OfType<MethodDeclarationSyntax>())
                    {
                        var candidates = method.ExplicitInterfaceSpecifier?.Name is { } specifier
                            ? [specifier]
                            : listed;
                        var match = candidates
                            .Select(written =>
                                (Written: written, Changed: _changed.FirstOrDefault(c => c.Name == Simple(written)))
                            )
                            .FirstOrDefault(pair =>
                                pair.Changed is not null
                                && pair.Changed.Methods.TryGetValue(method.Identifier.Text, out var v8)
                                && Parameters(method, v8)
                            );
                        if (match.Changed is { } changed)
                            Decide(file, type, method, match.Written, changed, interfaces, delegates);
                    }
                }
            }
        }

        private void Decide(
            CSharpFile file,
            TypeDeclarationSyntax type,
            MethodDeclarationSyntax method,
            TypeSyntax listed,
            Changed changed,
            List<InterfaceDeclarationSyntax> interfaces,
            HashSet<string> delegates
        )
        {
            var where = $"{Member(method)} in {file.Path}";
            ValueList<Evidence> evidence = [Evidence(file, method)];
            if (names.Declares(changed.Name) || !names.Refers(listed, changed.FullName))
            {
                found.Manual(
                    "ambiguous",
                    $"{where} may implement the {changed.Name} of the app library, which cannot be told without the "
                        + $"app's project. If it does, add the {TokenType} {Parameter} parameter that v9 requires.",
                    evidence
                );
                return;
            }
            if (method.Modifiers.Any(SyntaxKind.PartialKeyword))
            {
                found.Manual(
                    "partial",
                    $"{where} is a partial method. Add the {TokenType} {Parameter} parameter that the v9 {changed.Name} "
                        + "requires to both of its declarations.",
                    evidence
                );
                return;
            }
            if (SharedWith(type, method, interfaces) is { } other)
            {
                found.Manual(
                    "sharedMember",
                    $"{where} also implements {other}.{method.Identifier.Text}, which v9 did not change. Adding the "
                        + $"{TokenType} {Parameter} parameter that the v9 {changed.Name} requires would break that "
                        + "interface. Add it to both, or implement them with two methods.",
                    evidence
                );
                return;
            }
            if (delegates.Contains(method.Identifier.Text))
            {
                found.Manual(
                    "possibleMethodGroup",
                    $"{where} may be used as a delegate, which cannot be told without the app's project. Add the "
                        + $"{TokenType} {Parameter} parameter that the v9 {changed.Name} requires, and change the uses "
                        + "as delegates with it.",
                    evidence
                );
                return;
            }
            if (Uses(method))
            {
                found.Manual(
                    "nameConflict",
                    $"{where} already uses the name {Parameter}. Add the {TokenType} parameter that the v9 "
                        + $"{changed.Name} requires with another name, or rename what has that name.",
                    evidence
                );
                return;
            }
            found.AddToken(file, method, changed.Name);
            if (method.Modifiers.Any(SyntaxKind.VirtualKeyword) || method.Modifiers.Any(SyntaxKind.AbstractKeyword))
            {
                found.Manual(
                    "overrides",
                    $"{where} can be overridden. Its overrides cannot be found without the app's project, so add the "
                        + $"{TokenType} {Parameter} parameter to them too.",
                    evidence
                );
            }
        }

        // An interface of the app, other than the changed ones, that the type lists and that declares the method with
        // the same parameters.
        private static string? SharedWith(
            TypeDeclarationSyntax type,
            MethodDeclarationSyntax method,
            List<InterfaceDeclarationSyntax> interfaces
        )
        {
            var listed = type.BaseList?.Types.Select(baseType => Simple(baseType.Type)).ToHashSet() ?? [];
            return interfaces
                .Where(declared =>
                    listed.Contains(declared.Identifier.Text)
                    && _changed.All(changed => changed.Name != declared.Identifier.Text)
                    && declared
                        .Members.OfType<MethodDeclarationSyntax>()
                        .Any(other =>
                            other.Identifier.Text == method.Identifier.Text
                            && Parameters(other, _v8Methods[method.Identifier.Text])
                        )
                )
                .Select(declared => declared.Identifier.Text)
                .FirstOrDefault();
        }

        // Whether the parameters are written with these types, by their names without namespace, in this order.
        private static bool Parameters(MethodDeclarationSyntax method, string[] types) =>
            method.ParameterList.Parameters.Count == types.Length
            && method.ParameterList.Parameters.Zip(types).All(pair => Simple(pair.First.Type) == pair.Second);

        // The name of a type without its namespace, with string and decimal however they are written.
        private static string? Simple(TypeSyntax? type) =>
            type switch
            {
                PredefinedTypeSyntax predefined => predefined.Keyword.Text,
                NullableTypeSyntax nullable => Simple(nullable.ElementType),
                SimpleNameSyntax name => Keyword(name.Identifier.Text),
                QualifiedNameSyntax qualified => Keyword(qualified.Right.Identifier.Text),
                AliasQualifiedNameSyntax alias => Keyword(alias.Name.Identifier.Text),
                _ => null,
            };

        private static string Keyword(string name) =>
            name switch
            {
                "String" => "string",
                "Decimal" => "decimal",
                _ => name,
            };
    }

    // The expression the name is a method group in, when it is not called or given to nameof.
    private static ExpressionSyntax? AsDelegate(SimpleNameSyntax name)
    {
        ExpressionSyntax expression = name.Parent switch
        {
            MemberAccessExpressionSyntax access when access.Name == name => access,
            MemberBindingExpressionSyntax binding when binding.Name == name => binding,
            _ => name,
        };
        bool called = expression.Parent is InvocationExpressionSyntax call && call.Expression == expression;
        bool named = expression
            .Ancestors()
            .OfType<InvocationExpressionSyntax>()
            .Any(ancestor => ancestor.Expression is IdentifierNameSyntax { Identifier.Text: "nameof" });
        return called || named ? null : expression;
    }

    // The parameter goes last. What followed the last parameter, a comment or the line break, follows the comma. With
    // one parameter on each line the new one takes the indentation of the one before, so the parenthesis stays put.
    // A default on an explicit implementation has no effect, and the compiler warns about it.
    private static MethodDeclarationSyntax WithToken(MethodDeclarationSyntax method, TypeSyntax type)
    {
        var parameters = method.ParameterList.Parameters;
        var last = parameters[^1];
        var after = last.GetTrailingTrivia();
        bool lines = after.Any(SyntaxKind.EndOfLineTrivia);
        var token = SyntaxFactory
            .Parameter(SyntaxFactory.Identifier(Parameter))
            .WithType(type.WithTrailingTrivia(SyntaxFactory.Space));
        if (method.ExplicitInterfaceSpecifier is null)
        {
            token = token.WithDefault(
                SyntaxFactory.EqualsValueClause(
                    SyntaxFactory.Token(
                        SyntaxFactory.TriviaList(SyntaxFactory.Space),
                        SyntaxKind.EqualsToken,
                        SyntaxFactory.TriviaList(SyntaxFactory.Space)
                    ),
                    SyntaxFactory.LiteralExpression(SyntaxKind.DefaultLiteralExpression)
                )
            );
        }
        SyntaxToken comma;
        if (lines)
        {
            var indentation = last.GetLeadingTrivia()
                .LastOrDefault(trivia => trivia.IsKind(SyntaxKind.WhitespaceTrivia));
            comma = SyntaxFactory.Token(SyntaxKind.CommaToken).WithTrailingTrivia(after);
            token = token
                .WithLeadingTrivia(
                    indentation.IsKind(SyntaxKind.WhitespaceTrivia)
                        ? SyntaxFactory.TriviaList(indentation)
                        : SyntaxFactory.TriviaList()
                )
                .WithTrailingTrivia(after[^1]);
        }
        else
        {
            comma = SyntaxFactory
                .Token(SyntaxKind.CommaToken)
                .WithTrailingTrivia(
                    after.Reverse().SkipWhile(trivia => trivia.IsKind(SyntaxKind.WhitespaceTrivia)).Reverse()
                );
            token = token.WithLeadingTrivia(SyntaxFactory.Space);
        }
        var list = parameters.Replace(last, last.WithoutTrailingTrivia()).GetWithSeparators().Add(comma).Add(token);
        return method.WithParameterList(
            method.ParameterList.WithParameters(SyntaxFactory.SeparatedList<ParameterSyntax>(list))
        );
    }

    // Whether the name of the parameter is used anywhere in the method, as a parameter, a local or a member of the type.
    private static bool Uses(MethodDeclarationSyntax method) =>
        method
            .DescendantTokens()
            .Any(token => token.IsKind(SyntaxKind.IdentifierToken) && token.ValueText == Parameter);

    private static string Member(MethodDeclarationSyntax method) =>
        method.Parent is TypeDeclarationSyntax type
            ? $"{type.Identifier.Text}.{method.Identifier.Text}"
            : method.Identifier.Text;

    private static Evidence Evidence(CSharpFile file, MethodDeclarationSyntax method) =>
        new(file.Path, Number(method), Member(method));

    private static int Number(SyntaxNode node) => node.GetLocation().GetLineSpan().StartLinePosition.Line + 1;
}
