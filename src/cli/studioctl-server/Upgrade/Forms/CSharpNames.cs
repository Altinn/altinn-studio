using System.Runtime.CompilerServices;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Altinn.Studio.Cli.Upgrade.Forms;

/// <summary>
/// What a name in the app's code refers to, as far as the syntax of all its files tells. A name refers to a type of
/// the app library when the code imports the library's namespace where the name is written, or writes the namespace
/// in front of it, and the app declares no type of that name itself. The compiler would say the same for code that
/// compiles, unless another library the app uses has a type of that name too.
/// </summary>
/// <remarks>
/// Global using directives in the project file are not seen, so a name the app imports only there refers to nothing
/// here. A migration then leaves that code, and the compiler reports it.
/// </remarks>
internal sealed class CSharpNames
{
    private static readonly ConditionalWeakTable<CompilationUnitSyntax, FileNames> _cache = new();

    private readonly HashSet<string> _globalUsings;
    private readonly Dictionary<string, string?> _globalAliases;
    private readonly HashSet<string> _declared;

    private CSharpNames(
        HashSet<string> globalUsings,
        Dictionary<string, string?> globalAliases,
        HashSet<string> declared
    )
    {
        _globalUsings = globalUsings;
        _globalAliases = globalAliases;
        _declared = declared;
    }

    /// <summary>The names of the code of an app, from every file of it.</summary>
    public static CSharpNames Of(IEnumerable<CompilationUnitSyntax> files)
    {
        var globalUsings = new HashSet<string>(StringComparer.Ordinal);
        var globalAliases = new Dictionary<string, string?>(StringComparer.Ordinal);
        var declared = new HashSet<string>(StringComparer.Ordinal);
        foreach (var root in files)
        {
            var entry = _cache.GetValue(root, ScanFile);
            foreach (var ns in entry.GlobalUsings)
                globalUsings.Add(ns);
            foreach (var (alias, target) in entry.GlobalAliases)
            {
                if (!globalAliases.TryAdd(alias, target) && globalAliases[alias] != target)
                    globalAliases[alias] = null;
            }
            foreach (var name in entry.Declared)
                declared.Add(name);
        }
        return new CSharpNames(globalUsings, globalAliases, declared);
    }

    private static FileNames ScanFile(CompilationUnitSyntax root)
    {
        List<string>? globalUsings = null;
        List<(string Alias, string? Target)>? globalAliases = null;
        List<string>? declared = null;
        foreach (var directive in root.Usings)
        {
            if (!directive.GlobalKeyword.IsKind(SyntaxKind.GlobalKeyword))
                continue;
            if (IsNamespaceImport(directive))
            {
                globalUsings ??= [];
                globalUsings.Add(Dotted(directive.Name));
            }
            else if (directive.Alias is { Name.Identifier.Text: var alias })
            {
                globalAliases ??= [];
                globalAliases.Add((alias, NormalizedAliasTarget(directive.NamespaceOrType)));
            }
        }
        foreach (var node in root.DescendantNodes())
        {
            var name = node switch
            {
                BaseTypeDeclarationSyntax type => type.Identifier.Text,
                DelegateDeclarationSyntax type => type.Identifier.Text,
                TypeParameterSyntax type => type.Identifier.Text,
                _ => null,
            };
            if (name is not null)
            {
                declared ??= [];
                declared.Add(name);
            }
        }
        return new FileNames(
            globalUsings is null ? [] : [.. globalUsings],
            globalAliases is null ? [] : [.. globalAliases],
            declared is null ? [] : [.. declared]
        );
    }

    private sealed class FileNames(
        string[] globalUsings,
        (string Alias, string? Target)[] globalAliases,
        string[] declared
    )
    {
        public string[] GlobalUsings { get; } = globalUsings;
        public (string Alias, string? Target)[] GlobalAliases { get; } = globalAliases;
        public string[] Declared { get; } = declared;
    }

    /// <summary>Whether a global alias can hide a type name, including aliases in generated or linked files.</summary>
    public bool HasGlobalAliases(IEnumerable<CSharpFile> files)
    {
        if (_globalAliases.Count > 0)
            return true;
        var compilation = files
            .Select(file => file.Semantics?.Compilation)
            .FirstOrDefault(project => project is not null);
        return compilation?.SyntaxTrees.Any(tree =>
                tree.GetCompilationUnitRoot()
                    .Usings.Any(directive =>
                        directive.Alias is not null && directive.GlobalKeyword.IsKind(SyntaxKind.GlobalKeyword)
                    )
            ) == true;
    }

    /// <summary>Whether the app declares a type of this name.</summary>
    public bool Declares(string name) => _declared.Contains(name);

    /// <summary>Whether a using alias in scope at <paramref name="at"/> gives <paramref name="name"/> another meaning.</summary>
    public bool AliasesOther(SyntaxNode at, string name, string fullName)
    {
        var found = UsingsInScope(at).FirstOrDefault(directive => directive.Alias?.Name.Identifier.Text == name);
        if (found is not null)
            return !Targets(found, fullName);
        return _globalAliases.TryGetValue(name, out var target) && target != fullName;
    }

    /// <summary>
    /// Whether the types and extension methods of a namespace can be named without it where the node is: the code
    /// imports it there, or is in it.
    /// </summary>
    public bool Imports(SyntaxNode at, string @namespace)
    {
        if (_globalUsings.Contains(@namespace))
            return true;
        if (UsingsInScope(at).Any(directive => IsNamespaceImport(directive) && Dotted(directive.Name) == @namespace))
            return true;
        return Enclosing(at).Any(declared => declared == @namespace);
    }

    /// <summary>
    /// Whether a type or a type written in an expression refers to the library type of this full name. A name with a
    /// type argument, an alias or anything else that is not a plain name refers to none.
    /// </summary>
    public bool Refers(SyntaxNode name, string fullName)
    {
        int dot = fullName.LastIndexOf('.');
        string @namespace = fullName[..dot];
        string simple = fullName[(dot + 1)..];
        if (_declared.Contains(simple))
            return false;

        switch (name)
        {
            case NullableTypeSyntax nullable:
                return Refers(nullable.ElementType, fullName);
            case IdentifierNameSyntax identifier:
                return identifier.Identifier.Text == simple
                    && !AliasesOther(identifier, simple, fullName)
                    && !(IsExpressionReceiver(identifier) && Declarations(identifier, simple, inMember: true).Count > 0)
                    && Imports(name, @namespace);
        }

        // A namespace written in front is looked up in the namespaces the code is in. A using directive imports the
        // types of a namespace and not the namespaces in it.
        if (Written(name) is not { } written || !written.EndsWith("." + simple, StringComparison.Ordinal))
            return false;
        if (written.StartsWith("global::", StringComparison.Ordinal))
            return written["global::".Length..] == fullName;
        string first = written[..written.IndexOf('.')];
        if (
            AliasesOther(name, first, first)
            || (name is MemberAccessExpressionSyntax && Declarations(name, first, inMember: true).Count > 0)
        )
            return false;
        return written == fullName || Enclosing(name).Any(declared => declared + "." + written == fullName);
    }

    private static bool IsExpressionReceiver(IdentifierNameSyntax identifier) =>
        (identifier.Parent is MemberAccessExpressionSyntax access && access.Expression == identifier)
        || (identifier.Parent is ConditionalAccessExpressionSyntax conditional && conditional.Expression == identifier);

    private static bool Targets(UsingDirectiveSyntax directive, string fullName)
    {
        if (Written(directive.NamespaceOrType) is not { } written)
            return false;
        if (written.StartsWith("global::", StringComparison.Ordinal))
            return written["global::".Length..] == fullName;
        return written == fullName || Enclosing(directive).Any(declared => declared + "." + written == fullName);
    }

    private static string? NormalizedAliasTarget(TypeSyntax target)
    {
        if (Written(target) is not { } written)
            return null;
        return written.StartsWith("global::", StringComparison.Ordinal) ? written["global::".Length..] : written;
    }

    /// <summary>The types a name is declared with where it is used. A declaration without a type gives null.</summary>
    public static List<TypeSyntax?> Declarations(ExpressionSyntax name) =>
        name switch
        {
            IdentifierNameSyntax identifier => Declarations(identifier, identifier.Identifier.Text, inMember: true),
            MemberAccessExpressionSyntax { Expression: ThisExpressionSyntax, Name: var member } => Declarations(
                member,
                member.Identifier.Text,
                inMember: false
            ),
            _ => [],
        };

    /// <summary>
    /// The types a name is declared with where it is used: by every declaration of it in the member it is used in, or
    /// else by the members of the type the member is in. A declaration without a type written gives null. A name that
    /// is not declared there is inherited or not found, and gives none.
    /// </summary>
    /// <param name="use">Where the name is used.</param>
    /// <param name="name">The name.</param>
    /// <param name="inMember">False for a name written after <c>this.</c>, which only a member of the type declares.</param>
    public static List<TypeSyntax?> Declarations(SyntaxNode use, string name, bool inMember)
    {
        var member = use.Ancestors().OfType<MemberDeclarationSyntax>().FirstOrDefault();
        if (inMember && member is GlobalStatementSyntax && use.SyntaxTree.GetRoot() is CompilationUnitSyntax unit)
        {
            var topLevel = unit
                .Members.OfType<GlobalStatementSyntax>()
                .SelectMany(statement => statement.DescendantNodesAndSelf())
                .Select(node => DeclaredBy(node, name))
                .Where(declared => declared.Declares)
                .Select(declared => declared.Type)
                .ToList();
            if (topLevel.Count > 0)
                return topLevel;
        }
        else if (inMember && member is not null and not BaseTypeDeclarationSyntax)
        {
            var locals = member
                .DescendantNodesAndSelf()
                .Select(node => DeclaredBy(node, name))
                .Where(declared => declared.Declares)
                .Select(declared => declared.Type)
                .ToList();
            if (locals.Count > 0)
                return locals;
        }

        foreach (var type in use.AncestorsAndSelf().OfType<TypeDeclarationSyntax>())
        {
            var members = type.Members.SelectMany(declaration =>
                declaration switch
                {
                    BaseFieldDeclarationSyntax field => field
                        .Declaration.Variables.Where(variable => variable.Identifier.Text == name)
                        .Select(_ => (TypeSyntax?)field.Declaration.Type),
                    PropertyDeclarationSyntax property when property.Identifier.Text == name => [property.Type],
                    EventDeclarationSyntax @event when @event.Identifier.Text == name => [@event.Type],
                    MethodDeclarationSyntax method when method.Identifier.Text == name => [null],
                    BaseTypeDeclarationSyntax nested when nested.Identifier.Text == name => [null],
                    DelegateDeclarationSyntax nested when nested.Identifier.Text == name => [null],
                    _ => [],
                }
            );
            var parameters =
                type.ParameterList?.Parameters.Where(parameter => parameter.Identifier.Text == name)
                    .Select(parameter => parameter.Type)
                ?? [];
            List<TypeSyntax?> found = [.. members, .. parameters];
            if (found.Count > 0)
                return found;
        }
        return [];
    }

    private static (bool Declares, TypeSyntax? Type) DeclaredBy(SyntaxNode node, string name) =>
        node switch
        {
            VariableDeclaratorSyntax variable when variable.Identifier.Text == name => (
                true,
                variable.Parent is VariableDeclarationSyntax { Type: { IsVar: false } type } ? type : null
            ),
            ParameterSyntax parameter when parameter.Identifier.Text == name => (true, parameter.Type),
            SingleVariableDesignationSyntax designation when designation.Identifier.Text == name => (true, null),
            ForEachStatementSyntax loop when loop.Identifier.Text == name => (true, null),
            CatchDeclarationSyntax caught when caught.Identifier.Text == name => (true, null),
            LocalFunctionStatementSyntax function when function.Identifier.Text == name => (true, null),
            QueryClauseSyntax
            or QueryContinuationSyntax
                when node.ChildTokens().Any(token => token.IsKind(SyntaxKind.IdentifierToken) && token.Text == name) =>
                (true, null),
            _ => (false, null),
        };

    // The namespaces the node is in, from the innermost, with each namespace a namespace is in.
    private static IEnumerable<string> Enclosing(SyntaxNode at)
    {
        var parts = at.Ancestors()
            .OfType<BaseNamespaceDeclarationSyntax>()
            .Reverse()
            .SelectMany(declaration => Dotted(declaration.Name).Split('.'))
            .ToList();
        for (int count = parts.Count; count > 0; count--)
            yield return string.Join('.', parts.Take(count));
    }

    private static bool IsNamespaceImport(UsingDirectiveSyntax directive) =>
        directive.Alias is null && directive.StaticKeyword.IsKind(SyntaxKind.None) && directive.Name is not null;

    // A name as dots between identifiers, however it is spaced.
    private static string Dotted(NameSyntax? name) => Written(name) ?? "";

    private static string? Written(SyntaxNode? name) =>
        name switch
        {
            IdentifierNameSyntax identifier => identifier.Identifier.Text,
            QualifiedNameSyntax qualified => Join(Written(qualified.Left), Written(qualified.Right)),
            MemberAccessExpressionSyntax { RawKind: (int)SyntaxKind.SimpleMemberAccessExpression } access => Join(
                Written(access.Expression),
                Written(access.Name)
            ),
            AliasQualifiedNameSyntax { Alias.Identifier.Text: "global" } global => Written(global.Name) is { } rest
                ? "global::" + rest
                : null,
            _ => null,
        };

    private static string? Join(string? left, string? right) =>
        left is null || right is null || right.StartsWith("global::", StringComparison.Ordinal)
            ? null
            : left + "." + right;

    public static IEnumerable<UsingDirectiveSyntax> UsingsInScope(SyntaxNode at) =>
        at.AncestorsAndSelf()
            .SelectMany(scope =>
                scope switch
                {
                    CompilationUnitSyntax unit => unit.Usings,
                    BaseNamespaceDeclarationSyntax declaration => declaration.Usings,
                    _ => default,
                }
            );
}
