using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Altinn.Studio.Cli.Upgrade.Forms;

/// <summary>A place in a file that uses an API of the app library, and the name of what it uses there.</summary>
internal sealed record ApiUse(SyntaxNode At, string Symbol);

/// <summary>
/// Where the code of a file uses an API by its name. The syntax queries match a simple name, however it is written,
/// so they also find a name of the app's own that is the same. A detector of what only a person changes takes that
/// over missing a use. The queries with semantics find only what the compiler says is the app library's.
/// </summary>
internal static class ApiUses
{
    public static ArgumentSyntax? Argument(
        SeparatedSyntaxList<ArgumentSyntax> arguments,
        string name,
        int? position = null
    ) =>
        arguments.FirstOrDefault(argument => argument.NameColon?.Name.Identifier.Text == name)
        ?? (
            position is int index && index >= 0 && index < arguments.Count && arguments[index].NameColon is null
                ? arguments[index]
                : null
        );

    public static NameColonSyntax Rename(this NameColonSyntax name, string replacement) =>
        name.WithName(SyntaxFactory.IdentifierName(replacement).WithTriviaFrom(name.Name));

    public static string Member(MethodDeclarationSyntax method) =>
        method.Parent is TypeDeclarationSyntax type
            ? $"{type.Identifier.Text}.{method.Identifier.Text}"
            : method.Identifier.Text;

    /// <summary>A set of names, as they are written.</summary>
    public static IReadOnlySet<string> Names(params string[] names) =>
        new HashSet<string>(names, StringComparer.Ordinal);

    // A partial declaration can get its base class and interfaces from a file outside the editable app.
    public static bool MayHaveBaseTypes(TypeDeclarationSyntax type) =>
        type.BaseList is not null || type.Modifiers.Any(SyntaxKind.PartialKeyword);

    /// <summary>The declarations of types that have one of the names in their base list, as <c>Type : Name</c>.</summary>
    public static IEnumerable<ApiUse> Implementing(CompilationUnitSyntax root, IReadOnlySet<string> names) =>
        !CSharpFileIndex.Of(root).HasAnyIdentifier(names)
            ? []
            : from type in root.DescendantNodes().OfType<TypeDeclarationSyntax>()
            from listed in type.BaseList?.Types ?? default
            let name = Simple(listed.Type)
            where name is not null && names.Contains(name)
            select new ApiUse(type, $"{type.Identifier.Text} : {name}");

    /// <summary>
    /// The places a type is named, also as a type argument, in a creation and in <c>nameof</c>. A name after a dot is
    /// a member, unless something else is reached through it. The name a base list entry has is left to
    /// <see cref="Implementing"/>.
    /// </summary>
    public static IEnumerable<ApiUse> TypeReferences(CompilationUnitSyntax root, IReadOnlySet<string> names) =>
        !CSharpFileIndex.Of(root).HasAnyIdentifier(names)
            ? []
            : from name in root.DescendantNodes().OfType<SimpleNameSyntax>()
            where
                names.Contains(name.Identifier.Text)
                && !(
                    name.Parent is MemberAccessExpressionSyntax access
                    && access.Name == name
                    && !(access.Parent is MemberAccessExpressionSyntax outer && outer.Expression == access)
                )
                && !NamesBaseType(name)
            select new ApiUse(name, name.Identifier.Text);

    /// <summary>The declarations and other places that name one of the types.</summary>
    public static IEnumerable<ApiUse> Types(CompilationUnitSyntax root, IReadOnlySet<string> names) =>
        !CSharpFileIndex.Of(root).HasAnyIdentifier(names)
            ? []
            : Implementing(root, names).Concat(TypeReferences(root, names));

    /// <summary>The calls of methods of the names, at the name of the method.</summary>
    public static IEnumerable<(InvocationExpressionSyntax Call, SimpleNameSyntax Method)> NamedCalls(
        CompilationUnitSyntax root,
        IReadOnlySet<string> names
    ) =>
        !CSharpFileIndex.Of(root).HasAnyIdentifier(names)
            ? []
            : from call in root.DescendantNodes().OfType<InvocationExpressionSyntax>()
            let method = Method(call)
            where method is not null && names.Contains(method.Identifier.Text)
            select (call, method);

    public static IEnumerable<ApiUse> Calls(CompilationUnitSyntax root, IReadOnlySet<string> names) =>
        NamedCalls(root, names).Select(pair => new ApiUse(pair.Method, pair.Method.Identifier.Text));

    /// <summary>The calls of a method of the name that pass so many arguments.</summary>
    public static IEnumerable<ApiUse> Calls(CompilationUnitSyntax root, string name, int arguments) =>
        !CSharpFileIndex.Of(root).HasIdentifier(name)
            ? []
            : from call in root.DescendantNodes().OfType<InvocationExpressionSyntax>()
            let method = Method(call)
            where method?.Identifier.Text == name && call.ArgumentList.Arguments.Count == arguments
            select new ApiUse(method, name);

    /// <summary>
    /// The calls <c>Receiver.Method(..)</c> of methods of the names on a receiver of a name, for a method whose name
    /// is too common to find alone.
    /// </summary>
    public static IEnumerable<ApiUse> CallsOn(CompilationUnitSyntax root, string receiver, IReadOnlySet<string> names)
    {
        var index = CSharpFileIndex.Of(root);
        if (!index.HasIdentifier(receiver) || !index.HasAnyIdentifier(names))
            return [];
        return from call in root.DescendantNodes().OfType<InvocationExpressionSyntax>()
            where
                call.Expression is MemberAccessExpressionSyntax access
                && names.Contains(access.Name.Identifier.Text)
                && Trailing(access.Expression) == receiver
            let access = (MemberAccessExpressionSyntax)call.Expression
            select new ApiUse(access.Name, $"{receiver}.{access.Name.Identifier.Text}");
    }

    /// <summary>The declarations of a method of the name with so many parameters.</summary>
    public static IEnumerable<ApiUse> MethodDeclarations(CompilationUnitSyntax root, string name, int parameters) =>
        !CSharpFileIndex.Of(root).HasIdentifier(name)
            ? []
            : from method in root.DescendantNodes().OfType<MethodDeclarationSyntax>()
            where method.Identifier.Text == name && method.ParameterList.Parameters.Count == parameters
            select new ApiUse(method, name);

    /// <summary>The reads and writes <c>x.Member</c> and <c>x?.Member</c> of members of the names, whatever x is.</summary>
    public static IEnumerable<ApiUse> MemberReferences(CompilationUnitSyntax root, IReadOnlySet<string> names) =>
        !CSharpFileIndex.Of(root).HasAnyIdentifier(names)
            ? []
            : from node in root.DescendantNodes()
            let name = node switch
            {
                MemberAccessExpressionSyntax access => access.Name,
                MemberBindingExpressionSyntax binding => binding.Name,
                _ => null,
            }
            where name is not null && names.Contains(name.Identifier.Text)
            select new ApiUse(name, name.Identifier.Text);

    /// <summary>
    /// The members of the names that an object initializer of a type of the names sets, as <c>Type.Member</c>. For a
    /// member whose name is too common to find alone.
    /// </summary>
    public static IEnumerable<ApiUse> InitializerMembers(
        CompilationUnitSyntax root,
        IReadOnlySet<string> types,
        IReadOnlySet<string> members
    )
    {
        var index = CSharpFileIndex.Of(root);
        if (!index.HasAnyIdentifier(types) || !index.HasAnyIdentifier(members))
            return [];
        return from creation in root.DescendantNodes().OfType<BaseObjectCreationExpressionSyntax>()
            let type = CreatedType(creation)
            let initializer = creation.Initializer
            where type is not null && types.Contains(type) && initializer is not null
            from assignment in initializer.Expressions.OfType<AssignmentExpressionSyntax>()
            where assignment.Left is IdentifierNameSyntax member && members.Contains(member.Identifier.Text)
            select new ApiUse(assignment, $"{type}.{((IdentifierNameSyntax)assignment.Left).Identifier.Text}");
    }

    /// <summary>Creations that pass a function or an argument that does not name the expected type.</summary>
    public static IEnumerable<ApiUse> CreationsWithout(
        CompilationUnitSyntax root,
        IReadOnlySet<string> types,
        int index,
        string expected
    ) =>
        !CSharpFileIndex.Of(root).HasAnyIdentifier(types)
            ? []
            : from creation in Creations(root, types, index)
            where
                creation.Argument is AnonymousFunctionExpressionSyntax
                || !creation
                    .Argument.DescendantNodesAndSelf()
                    .OfType<SimpleNameSyntax>()
                    .Any(name => name.Identifier.Text == expected)
            select new ApiUse(creation.Node, $"new {creation.Type}");

    /// <summary>The using directives of the namespace or a namespace in it, also with an alias.</summary>
    public static IEnumerable<ApiUse> Usings(CompilationUnitSyntax root, string @namespace) =>
        !CSharpFileIndex.Of(root).HasNamespaceTokens(@namespace)
            ? []
            : from directive in root.DescendantNodes().OfType<UsingDirectiveSyntax>()
            let name = directive.Name?.ToString()
            where name is not null && Within(WithoutGlobal(name), @namespace)
            select new ApiUse(directive, $"using {name}");

    /// <summary>
    /// The using directives of the namespace or a namespace in it that a move of the namespace leaves: one with an
    /// alias, and one written from <c>global::</c>.
    /// </summary>
    public static IEnumerable<ApiUse> UnmovedUsings(CompilationUnitSyntax root, string @namespace)
    {
        if (!CSharpFileIndex.Of(root).HasNamespaceTokens(@namespace))
            return [];
        return from directive in root.DescendantNodes().OfType<UsingDirectiveSyntax>()
            let name = directive.Name?.ToString()
            where
                name is not null
                && (directive.Alias is not null || name.StartsWith("global::", StringComparison.Ordinal))
                && Within(WithoutGlobal(name), @namespace)
            select new ApiUse(
                directive,
                directive.Alias is null ? $"using {name}" : $"using {directive.Alias.Name} = {name}"
            );
    }

    /// <summary>
    /// The names written with the namespace or a namespace in it in front, as a type or in an expression, outside
    /// using directives. Only the whole name is found, not the names it is made of.
    /// </summary>
    public static IEnumerable<ApiUse> Qualified(CompilationUnitSyntax root, string @namespace)
    {
        if (!CSharpFileIndex.Of(root).HasNamespaceTokens(@namespace))
            return [];
        var dot = @namespace.IndexOf('.');
        var first = dot >= 0 ? @namespace[..dot] : @namespace;
        var types =
            from qualified in root.DescendantNodes().OfType<QualifiedNameSyntax>()
            where
                qualified.Parent is not QualifiedNameSyntax
                && LeftmostIdentifier(qualified) == first
                && qualified.FirstAncestorOrSelf<UsingDirectiveSyntax>() is null
            select (SyntaxNode)qualified;
        var expressions =
            from access in root.DescendantNodes().OfType<MemberAccessExpressionSyntax>()
            where
                !(access.Parent is MemberAccessExpressionSyntax outer && outer.Expression == access)
                && (LeftmostIdentifier(access) is not { } left || left == first)
            select (SyntaxNode)access;
        return from node in types.Concat(expressions)
            let name = node.ToString()
            where WithoutGlobal(name).StartsWith(@namespace + ".", StringComparison.Ordinal)
            select new ApiUse(node, name);
    }

    private static string? LeftmostIdentifier(SyntaxNode node)
    {
        while (true)
        {
            switch (node)
            {
                case QualifiedNameSyntax qualified:
                    node = qualified.Left;
                    break;
                case MemberAccessExpressionSyntax access:
                    node = access.Expression;
                    break;
                case AliasQualifiedNameSyntax alias:
                    return alias.Alias.Identifier.Text == "global"
                        ? alias.Name.Identifier.Text
                        : alias.Alias.Identifier.Text;
                case SimpleNameSyntax simple:
                    return simple.Identifier.Text;
                default:
                    return null;
            }
        }
    }

    /// <summary>The names of types of the app library of the names, also where one is an attribute.</summary>
    public static IEnumerable<ApiUse> LibraryTypes(
        CompilationUnitSyntax root,
        SemanticModel semantics,
        IReadOnlySet<string> names
    ) =>
        !CSharpFileIndex.Of(root).HasAnyIdentifier(names)
            ? []
            : from name in root.DescendantNodes().OfType<SimpleNameSyntax>()
            where
                names.Contains(name.Identifier.Text)
                && NamedType(semantics.GetSymbolInfo(name).Symbol) is { } type
                && AppLibrary.Declares(type)
            select new ApiUse(name, name.Identifier.Text);

    // The name of an attribute is bound to its constructor.
    private static INamedTypeSymbol? NamedType(ISymbol? symbol) =>
        symbol switch
        {
            INamedTypeSymbol type => type,
            IMethodSymbol { MethodKind: MethodKind.Constructor } constructor => constructor.ContainingType,
            _ => null,
        };

    /// <summary>
    /// The calls of methods of the app library of the names, of a type of a name when one is given, and that the
    /// method passes the test. An extension method is tested as declared, with the receiver as a parameter.
    /// </summary>
    public static IEnumerable<ApiUse> LibraryCalls(
        CompilationUnitSyntax root,
        SemanticModel semantics,
        IReadOnlySet<string> names,
        string? type = null,
        Func<IMethodSymbol, bool>? test = null
    )
    {
        if (!CSharpFileIndex.Of(root).HasAnyIdentifier(names))
            yield break;
        foreach (var call in root.DescendantNodes().OfType<InvocationExpressionSyntax>())
        {
            if (Method(call) is not { } name || !names.Contains(name.Identifier.Text))
                continue;
            if (semantics.GetSymbolInfo(call).Symbol is not IMethodSymbol bound)
                continue;
            var method = bound.ReducedFrom ?? bound;
            if (
                AppLibrary.Declares(method)
                && (type is null || method.ContainingType?.Name == type)
                && (test is null || test(method))
            )
                yield return new ApiUse(name, name.Identifier.Text);
        }
    }

    /// <summary>The reads and writes of properties and fields of the app library of the names.</summary>
    public static IEnumerable<ApiUse> LibraryMemberReferences(
        CompilationUnitSyntax root,
        SemanticModel semantics,
        IReadOnlySet<string> names
    ) =>
        !CSharpFileIndex.Of(root).HasAnyIdentifier(names)
            ? []
            : from name in root.DescendantNodes().OfType<SimpleNameSyntax>()
            where
                names.Contains(name.Identifier.Text)
                && semantics.GetSymbolInfo(name).Symbol is (IPropertySymbol or IFieldSymbol) and var member
                && AppLibrary.Declares(member)
            select new ApiUse(name, name.Identifier.Text);

    /// <summary>The name of the method a call calls, where the call is reported.</summary>
    public static SimpleNameSyntax? Method(InvocationExpressionSyntax call) => Method(call.Expression);

    public static SimpleNameSyntax? Method(ExpressionSyntax expression) =>
        expression switch
        {
            MemberAccessExpressionSyntax access => access.Name,
            MemberBindingExpressionSyntax binding => binding.Name,
            SimpleNameSyntax simple => simple,
            _ => null,
        };

    /// <summary>The last name of a name or a member access.</summary>
    public static string? Trailing(ExpressionSyntax expression) =>
        expression switch
        {
            SimpleNameSyntax simple => simple.Identifier.Text,
            MemberAccessExpressionSyntax access => access.Name.Identifier.Text,
            AliasQualifiedNameSyntax alias => alias.Name.Identifier.Text,
            _ => null,
        };

    public static string? TrailingName(SyntaxNode? node) =>
        node switch
        {
            QualifiedNameSyntax qualified => qualified.Right.Identifier.Text,
            ExpressionSyntax expression => Trailing(expression),
            _ => null,
        };

    public static string? Simple(SyntaxNode? node) =>
        node is NullableTypeSyntax nullable ? Simple(nullable.ElementType) : TrailingName(node);

    // The type new(..) takes from where it is written: its own, that of the variable or property it is given to, or
    // that of the member that returns it.
    public static SyntaxNode? CreationTarget(BaseObjectCreationExpressionSyntax creation) =>
        creation switch
        {
            ObjectCreationExpressionSyntax { Type: var type } => type,
            _ => creation.Parent switch
            {
                EqualsValueClauseSyntax
                {
                    Parent: VariableDeclaratorSyntax { Parent: VariableDeclarationSyntax declaration },
                } => declaration.Type,
                EqualsValueClauseSyntax { Parent: PropertyDeclarationSyntax property } => property.Type,
                ReturnStatementSyntax or ArrowExpressionClauseSyntax => creation
                    .Ancestors()
                    .FirstOrDefault(node =>
                        node
                            is AnonymousFunctionExpressionSyntax
                                or LocalFunctionStatementSyntax
                                or AccessorDeclarationSyntax
                                or MemberDeclarationSyntax
                    ) switch
                {
                    MethodDeclarationSyntax method => method.ReturnType,
                    LocalFunctionStatementSyntax function => function.ReturnType,
                    PropertyDeclarationSyntax property => property.Type,
                    AccessorDeclarationSyntax accessor => accessor,
                    _ => null,
                },
                _ => null,
            },
        };

    // The name of the type a creation creates. A new() without a type takes the type of the variable, property or
    // parameter it is the value of, and none from where something else decides it.
    private static string? CreatedType(BaseObjectCreationExpressionSyntax creation)
    {
        if (creation is ObjectCreationExpressionSyntax typed)
            return Simple(typed.Type);
        foreach (var node in creation.Ancestors())
        {
            switch (node)
            {
                case VariableDeclarationSyntax variable:
                    return Simple(variable.Type);
                case PropertyDeclarationSyntax property:
                    return Simple(property.Type);
                case ParameterSyntax parameter:
                    return Simple(parameter.Type);
                case AssignmentExpressionSyntax
                or ArgumentSyntax
                or ReturnStatementSyntax
                or ArrowExpressionClauseSyntax
                or InitializerExpressionSyntax:
                    return null;
            }
        }
        return null;
    }

    private static IEnumerable<(SyntaxNode Node, string Type, ExpressionSyntax Argument)> Creations(
        CompilationUnitSyntax root,
        IReadOnlySet<string> types,
        int index
    ) =>
        from creation in root.DescendantNodes().OfType<BaseObjectCreationExpressionSyntax>()
        let type = CreatedType(creation)
        let arguments = creation.ArgumentList
        where type is not null && types.Contains(type) && arguments is not null && arguments.Arguments.Count > index
        select ((SyntaxNode)creation, type, arguments.Arguments[index].Expression);

    // Whether the name is the one a base list entry names, and not a type argument in it.
    private static bool NamesBaseType(SimpleNameSyntax name) =>
        name.FirstAncestorOrSelf<BaseTypeSyntax>() is { } listed
        && name
            == listed.Type switch
            {
                QualifiedNameSyntax qualified => qualified.Right,
                AliasQualifiedNameSyntax alias => alias.Name,
                var type => type,
            };

    private static bool Within(string name, string @namespace) =>
        name == @namespace || name.StartsWith(@namespace + ".", StringComparison.Ordinal);

    private static string WithoutGlobal(string name) =>
        name.StartsWith("global::", StringComparison.Ordinal) ? name["global::".Length..] : name;
}
