using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace Altinn.Studio.Cli.UpgradeV2.V8ToV9;

internal enum PipelineRole
{
    Execute,
    Phase,
    Helper,
}

/// <summary>A method that takes or returns the previews' builder, and what is known about it.</summary>
internal sealed class PipelineMethod(PipelineFile file, MethodDeclarationSyntax method, PipelineRole role)
{
    public PipelineFile File { get; } = file;
    public MethodDeclarationSyntax Method { get; } = method;
    public PipelineRole Role { get; } = role;

    /// <summary>The names in the method that hold the builder.</summary>
    public HashSet<string> Builders { get; } = new(StringComparer.Ordinal);

    /// <summary>The variants the method composes, from what it is and what calls it.</summary>
    public HashSet<string> Variants { get; } = new(StringComparer.Ordinal);
}

/// <summary>A method or local function of the app that a composition can pass as a step.</summary>
internal sealed class PipelineStepFunction(PipelineFile file, SyntaxNode declaration)
{
    public PipelineFile File { get; } = file;

    /// <summary>A <see cref="MethodDeclarationSyntax"/> or a <see cref="LocalFunctionStatementSyntax"/>.</summary>
    public SyntaxNode Declaration { get; } = declaration;

    public bool IsLocal => Declaration is LocalFunctionStatementSyntax;

    public string Name =>
        Declaration switch
        {
            MethodDeclarationSyntax method => method.Identifier.ValueText,
            LocalFunctionStatementSyntax local => local.Identifier.ValueText,
            _ => "",
        };

    public ParameterListSyntax Parameters =>
        Declaration switch
        {
            MethodDeclarationSyntax method => method.ParameterList,
            LocalFunctionStatementSyntax local => local.ParameterList,
            _ => SyntaxFactory.ParameterList(),
        };
}

/// <summary>
/// Finds the app's own methods that a call or method group reaches, the way C# looks a method up by name. A bare or
/// <c>this.</c> name looks in the caller's type and its bases, then for a bare name in its containing types and
/// <c>using static</c> types; <c>base.</c> looks in the bases; a name through a type name looks in that type; and a
/// call on the builder looks among extension methods. It finds the methods taking or returning the builder, and any
/// function of the app that a composition passes as a step, local functions included.
/// </summary>
internal sealed class PipelineHelperResolver
{
    private static readonly HashSet<string> _chainingCalls = new(StringComparer.Ordinal)
    {
        PipelineApiNames.Stage,
        PreviewPipelineApi.HandleReplies,
    };

    private readonly Dictionary<string, List<PipelineMethod>> _byType = new(StringComparer.Ordinal);
    private readonly List<PipelineMethod> _extensions = [];
    private readonly Dictionary<(SyntaxTree Tree, TextSpan Span), PipelineStepFunction> _localFunctions = [];
    private readonly Dictionary<string, List<PipelineStepFunction>> _functionsByType = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<TypeDeclarationSyntax>> _typesByName = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<TypeDeclarationSyntax>> _typesByKey = new(StringComparer.Ordinal);
    private readonly List<UsingDirectiveSyntax> _globalStaticUsings = [];

    /// <summary>The names of the app's fields and properties whose type names the builder, such as a type argument.</summary>
    public HashSet<string> BuilderMembers { get; } = new(StringComparer.Ordinal);

    public IEnumerable<PipelineStepFunction> Methods => _functionsByType.Values.SelectMany(static methods => methods);

    public PipelineHelperResolver(IEnumerable<PipelineFile> files, IEnumerable<PipelineMethod> methods)
    {
        foreach (var file in files)
        {
            foreach (var type in file.Root.DescendantNodes().OfType<TypeDeclarationSyntax>())
            {
                Add(_typesByName, type.Identifier.ValueText, type);
                Add(_typesByKey, TypeKey(type), type);
            }

            _globalStaticUsings.AddRange(
                file.Root.Usings.Where(static u => u.GlobalKeyword != default && u.StaticKeyword != default)
            );
            foreach (var member in file.Root.DescendantNodes().OfType<MemberDeclarationSyntax>())
            {
                switch (member)
                {
                    case BaseFieldDeclarationSyntax field
                        when PipelineSyntax.BuilderReferences(field.Declaration.Type).Any():
                        BuilderMembers.UnionWith(
                            field.Declaration.Variables.Select(static v => v.Identifier.ValueText)
                        );
                        break;
                    case PropertyDeclarationSyntax property when PipelineSyntax.BuilderReferences(property.Type).Any():
                        BuilderMembers.Add(property.Identifier.ValueText);
                        break;
                    case MethodDeclarationSyntax method when method.Parent is TypeDeclarationSyntax type:
                        Add(_functionsByType, TypeKey(type), new PipelineStepFunction(file, method));
                        break;
                }
            }
        }

        foreach (var method in methods)
        {
            if (method.Method.Parent is TypeDeclarationSyntax type)
                Add(_byType, TypeKey(type), method);

            if (
                method.Method.ParameterList.Parameters is [var first, ..]
                && first.Modifiers.Any(SyntaxKind.ThisKeyword)
            )
            {
                _extensions.Add(method);
            }
        }
    }

    public IReadOnlyList<PipelineMethod> Resolve(InvocationExpressionSyntax invocation, PipelineMethod caller)
    {
        var arguments = invocation.ArgumentList.Arguments.Count;
        // The builder's own methods win over an extension method.
        if (
            invocation.Expression is MemberAccessExpressionSyntax { Expression: var receiver, Name: var name }
            && !PreviewPipelineApi.IsBuilderMethod(name.Identifier.ValueText)
            && receiver is not ThisExpressionSyntax and not BaseExpressionSyntax
            && IsBuilderExpression(receiver, caller)
        )
        {
            return
            [
                .. _extensions.Where(m =>
                    m.Method.Identifier.ValueText == name.Identifier.ValueText
                    && PipelineSyntax.Fits(m.Method.ParameterList, arguments + 1)
                ),
            ];
        }

        return ByName(
            invocation.Expression,
            caller.File,
            _byType,
            static method => method.Method.Identifier.ValueText,
            method => PipelineSyntax.Fits(method.Method.ParameterList, arguments)
        );
    }

    /// <summary>The app's functions that a call's target or a method group names, among those whose parameters fit.</summary>
    public IReadOnlyList<PipelineStepFunction> ResolveFunction(
        ExpressionSyntax target,
        PipelineFile file,
        Func<ParameterListSyntax, bool> fits
    )
    {
        if (target is SimpleNameSyntax { Identifier.ValueText: var localName })
        {
            var locals = target
                .Ancestors()
                .OfType<MemberDeclarationSyntax>()
                .FirstOrDefault()
                ?.DescendantNodes()
                .OfType<LocalFunctionStatementSyntax>()
                .Where(local => local.Identifier.ValueText == localName && fits(local.ParameterList))
                .Select(local => LocalFunction(local, file))
                .ToList();
            if (locals is { Count: > 0 })
                return locals;
        }

        return ByName(
            target,
            file,
            _functionsByType,
            static function => function.Name,
            function => fits(function.Parameters)
        );
    }

    /// <summary>
    /// The names that hold the builder in the method: its parameters and locals declared <c>PipelineBuilder</c>, and
    /// <c>var</c> locals initialized with a chain on one.
    /// </summary>
    public void CollectBuilders(PipelineMethod method)
    {
        foreach (var node in method.Method.DescendantNodes())
        {
            switch (node)
            {
                case ParameterSyntax parameter when PipelineSyntax.IsBuilder(parameter.Type):
                    method.Builders.Add(parameter.Identifier.ValueText);
                    break;
                case DeclarationExpressionSyntax
                {
                    Designation: SingleVariableDesignationSyntax designation,
                } declaration when PipelineSyntax.IsBuilder(declaration.Type):
                    method.Builders.Add(designation.Identifier.ValueText);
                    break;
                case VariableDeclarationSyntax variable:
                    var declared = PipelineSyntax.IsBuilder(variable.Type);
                    foreach (var declarator in variable.Variables)
                    {
                        if (
                            declared
                            || (
                                variable.Type.IsVar
                                && declarator.Initializer is { } initializer
                                && IsBuilderExpression(initializer.Value, method)
                            )
                        )
                        {
                            method.Builders.Add(declarator.Identifier.ValueText);
                        }
                    }

                    break;
            }
        }
    }

    /// <summary>
    /// A <c>Define</c> method composes its own variant. A helper composes what its calls on the builder need, and what
    /// the <c>Define</c> methods that pass it their builder compose.
    /// </summary>
    public void DecideVariants(IReadOnlyList<PipelineMethod> methods)
    {
        foreach (var method in methods.Where(static method => method.Role != PipelineRole.Helper))
        {
            var variant =
                method.Role == PipelineRole.Execute
                    ? PipelineApiNames.ServiceTaskVariant
                    : PipelineApiNames.LifecycleVariant;
            method.Variants.Add(variant);
            foreach (var invocation in method.Method.DescendantNodes().OfType<InvocationExpressionSyntax>())
            {
                var passesBuilder =
                    invocation.ArgumentList.Arguments.Any(argument => IsBuilderExpression(argument.Expression, method))
                    || (
                        invocation.Expression is MemberAccessExpressionSyntax { Expression: var receiver }
                        && IsBuilderExpression(receiver, method)
                    );
                if (!passesBuilder)
                    continue;

                foreach (var helper in Resolve(invocation, method).Where(static h => h.Role == PipelineRole.Helper))
                    helper.Variants.Add(variant);
            }
        }

        foreach (var method in methods.Where(static method => method.Role == PipelineRole.Helper))
        {
            foreach (var (name, invocation) in BuilderCalls(method))
            {
                if (
                    name
                        is PreviewPipelineApi.Finally
                            or PreviewPipelineApi.HandleReplies
                            or PreviewPipelineApi.ConcludeOnReplies
                    || PipelineSyntax.HasOutArgument(invocation)
                )
                {
                    method.Variants.Add(PipelineApiNames.ServiceTaskVariant);
                }
                else if (name == PreviewPipelineApi.Build)
                {
                    method.Variants.Add(PipelineApiNames.LifecycleVariant);
                }
            }
        }
    }

    /// <summary>The calls in the method whose receiver is the builder, other than to the app's own extension methods.</summary>
    public IEnumerable<(string Name, InvocationExpressionSyntax Invocation)> BuilderCalls(PipelineMethod method)
    {
        foreach (var invocation in method.Method.DescendantNodes().OfType<InvocationExpressionSyntax>())
        {
            if (
                invocation.Expression is MemberAccessExpressionSyntax { Expression: var receiver, Name: var name }
                && IsBuilderExpression(receiver, method)
                && Resolve(invocation, method).Count == 0
            )
            {
                yield return (name.Identifier.ValueText, invocation);
            }
        }
    }

    /// <summary>
    /// Whether the expression is the previews' builder: a name that holds the builder, a call to an app method declared
    /// to return one, or a <c>Stage</c> or <c>HandleReplies</c> on one of those.
    /// </summary>
    public bool IsBuilderExpression(ExpressionSyntax expression, PipelineMethod method) =>
        PipelineSyntax.Unwrap(expression) switch
        {
            IdentifierNameSyntax identifier => method.Builders.Contains(identifier.Identifier.ValueText),
            InvocationExpressionSyntax
            {
                Expression: MemberAccessExpressionSyntax { Name: var name, Expression: var receiver },
            } when _chainingCalls.Contains(name.Identifier.ValueText) => IsBuilderExpression(receiver, method),
            InvocationExpressionSyntax invocation => Resolve(invocation, method) is { Count: > 0 } targets
                && targets.All(static target => PipelineSyntax.IsBuilder(target.Method.ReturnType)),
            _ => false,
        };

    /// <summary>The one <see cref="PipelineStepFunction"/> for the local function, however often it is found.</summary>
    private PipelineStepFunction LocalFunction(LocalFunctionStatementSyntax declaration, PipelineFile file)
    {
        if (!_localFunctions.TryGetValue((declaration.SyntaxTree, declaration.Span), out var function))
        {
            function = new PipelineStepFunction(file, declaration);
            _localFunctions[(declaration.SyntaxTree, declaration.Span)] = function;
        }

        return function;
    }

    private IReadOnlyList<T> ByName<T>(
        ExpressionSyntax target,
        PipelineFile file,
        Dictionary<string, List<T>> byType,
        Func<T, string> nameOf,
        Func<T, bool> fits
    )
    {
        var callerType = target.FirstAncestorOrSelf<TypeDeclarationSyntax>();
        List<T>? InHierarchyNamed(TypeDeclarationSyntax type, string name) =>
            InHierarchy(type, [], key => byType.GetValueOrDefault(key), m => nameOf(m) == name && fits(m));

        switch (target)
        {
            case SimpleNameSyntax name:
                for (var type = callerType; type is not null; type = type.Parent as TypeDeclarationSyntax)
                {
                    if (InHierarchyNamed(type, name.Identifier.ValueText) is { } found)
                        return found;
                }

                // The innermost namespace declaration's usings first, as C# looks.
                return target
                        .Ancestors()
                        .OfType<BaseNamespaceDeclarationSyntax>()
                        .SelectMany(static ns => ns.Usings)
                        .Concat(file.Root.Usings)
                        .Where(static u => u.StaticKeyword != default)
                        .Concat(_globalStaticUsings)
                        .SelectMany(u => TypesNamed(u.NamespaceOrType))
                        .Select(type => InHierarchyNamed(type, name.Identifier.ValueText))
                        .FirstOrDefault(static found => found is not null)
                    ?? [];
            case MemberAccessExpressionSyntax { Expression: ThisExpressionSyntax, Name: var name }
                when callerType is not null:
                return InHierarchyNamed(callerType, name.Identifier.ValueText) ?? [];
            case MemberAccessExpressionSyntax { Expression: BaseExpressionSyntax, Name: var name }
                when callerType is not null:
                return Bases(callerType)
                        .Select(type => InHierarchyNamed(type, name.Identifier.ValueText))
                        .FirstOrDefault(static found => found is not null)
                    ?? [];
            case MemberAccessExpressionSyntax { Expression: var receiver, Name: var name }:
                if (
                    receiver is IdentifierNameSyntax local
                    && target.FirstAncestorOrSelf<MemberDeclarationSyntax>() is { } member
                    && DeclaresLocal(member, local.Identifier.ValueText)
                )
                {
                    return [];
                }

                return TypesNamed(receiver)
                        .Select(type => InHierarchyNamed(type, name.Identifier.ValueText))
                        .FirstOrDefault(static found => found is not null)
                    ?? [];
            default:
                return [];
        }
    }

    /// <summary>The members that match in the nearest of the type, across its partial declarations, and its bases.</summary>
    private List<T>? InHierarchy<T>(
        TypeDeclarationSyntax type,
        HashSet<string> seen,
        Func<string, List<T>?> members,
        Func<T, bool> matches
    )
    {
        var key = TypeKey(type);
        if (!seen.Add(key))
            return null;

        if (members(key)?.Where(matches).ToList() is { Count: > 0 } here)
            return here;

        return Bases(type)
            .Select(baseType => InHierarchy(baseType, seen, members, matches))
            .FirstOrDefault(static found => found is not null);
    }

    /// <summary>The app's types that the type's declarations name as bases.</summary>
    private IEnumerable<TypeDeclarationSyntax> Bases(TypeDeclarationSyntax type) =>
        _typesByKey[TypeKey(type)]
            .SelectMany(static part => part.BaseList?.Types ?? default)
            .SelectMany(baseType => TypesNamed(baseType.Type));

    /// <summary>The app's types with the simple name that a type or an expression naming one ends with.</summary>
    private IEnumerable<TypeDeclarationSyntax> TypesNamed(SyntaxNode node) =>
        (
            node switch
            {
                SimpleNameSyntax simple => simple.Identifier.ValueText,
                QualifiedNameSyntax qualified => qualified.Right.Identifier.ValueText,
                AliasQualifiedNameSyntax alias => alias.Name.Identifier.ValueText,
                MemberAccessExpressionSyntax access => access.Name.Identifier.ValueText,
                _ => null,
            }
        )
            is { } name
        && _typesByName.TryGetValue(name, out var types)
            ? types
            : [];

    private static bool DeclaresLocal(SyntaxNode member, string name) =>
        member
            .DescendantNodes()
            .Any(node =>
                node switch
                {
                    ParameterSyntax parameter => parameter.Identifier.ValueText == name,
                    VariableDeclaratorSyntax variable => variable.Identifier.ValueText == name,
                    SingleVariableDesignationSyntax designation => designation.Identifier.ValueText == name,
                    ForEachStatementSyntax loop => loop.Identifier.ValueText == name,
                    _ => false,
                }
            );

    /// <summary>A type's name with its namespaces and containing types, which its partial declarations share.</summary>
    private static string TypeKey(TypeDeclarationSyntax type) =>
        string.Join(
            '.',
            type.AncestorsAndSelf()
                .Reverse()
                .Select(static node =>
                    node switch
                    {
                        BaseNamespaceDeclarationSyntax ns => ns.Name.ToString(),
                        TypeDeclarationSyntax declaration => declaration.Identifier.ValueText
                            + (declaration.TypeParameterList is { } list ? $"`{list.Parameters.Count}" : ""),
                        _ => null,
                    }
                )
                .OfType<string>()
        );

    private static void Add<T>(Dictionary<string, List<T>> index, string key, T value)
    {
        if (!index.TryGetValue(key, out var values))
        {
            values = [];
            index[key] = values;
        }

        values.Add(value);
    }
}
