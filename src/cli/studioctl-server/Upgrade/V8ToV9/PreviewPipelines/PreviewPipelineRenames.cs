using System.Text.RegularExpressions;
using Altinn.Studio.Cli.Upgrade.Forms;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Altinn.Studio.Cli.Upgrade.V8ToV9;

/// <summary>
/// Renames the previews' types, members, parameters and doc references that mean the same wherever they stand, and
/// reports what still names the previews' API afterwards.
/// </summary>
internal static class PreviewPipelineRenames
{
    private static readonly HashSet<string> _heldMemberNames = PreviewPipelineApi
        .RenamedMembers.Where(static r => r is { OnInstance: false, Returned: not null })
        .Select(static r => r.Member)
        .ToHashSet(StringComparer.Ordinal);

    private static readonly HashSet<string> _heldTypeNames = PreviewPipelineApi
        .RenamedMembers.Where(static r => r is { OnInstance: false, Returned: not null })
        .Select(static r => r.Type)
        .ToHashSet(StringComparer.Ordinal);

    private static readonly HashSet<string> _renameTriggers = BuildRenameTriggers();
    private static readonly HashSet<string> _leftoverTriggers = BuildLeftoverTriggers();

    private static HashSet<string> BuildRenameTriggers()
    {
        var set = new HashSet<string>(PreviewPipelineApi.RenamedTypes.Keys, StringComparer.Ordinal);
        foreach (var member in PreviewPipelineApi.RenamedMembers)
            set.Add(member.Member);
        foreach (var parameter in PreviewPipelineApi.RenamedParameters)
            set.Add(parameter.Parameter);
        return set;
    }

    private static HashSet<string> BuildLeftoverTriggers()
    {
        var set = new HashSet<string>(PreviewPipelineApi.RemovedTypes.Keys, StringComparer.Ordinal);
        set.UnionWith(PreviewPipelineApi.CreatedByFactories.Keys);
        foreach (var member in PreviewPipelineApi.RenamedMembers)
        {
            if (member.OnInstance)
                set.Add(member.Type);
        }
        foreach (var parameter in PreviewPipelineApi.RenamedParameters)
            set.Add(parameter.Type);
        return set;
    }

    /// <summary>
    /// Marks a call to a renamed member whose result the app holds as the type the previews' member returned, which
    /// the renamed one does not return, so that <see cref="RenameEverywhere"/> leaves it and reports it. Runs before
    /// anything is rewritten, so that it sees the code as the app wrote it.
    /// </summary>
    public static void MarkHeldResults(IEnumerable<CSharpFile> files, PipelineTypeNames names)
    {
        foreach (var file in files)
        {
            var index = CSharpFileIndex.Of(file.Root);
            if (!index.HasAnyIdentifier(_heldTypeNames) || !index.HasAnyIdentifier(_heldMemberNames))
                continue;
            var held = file
                .Root.DescendantNodes()
                .OfType<InvocationExpressionSyntax>()
                .Where(call =>
                    call.Expression is MemberAccessExpressionSyntax access
                    && PreviewPipelineApi.RenamedMembers.Any(rename =>
                        rename is { OnInstance: false, Returned: { } returned }
                        && rename.Member == access.Name.Identifier.ValueText
                        && PipelineSyntax.NamesAltinnType(access.Expression, rename.Type, names)
                        && IsHeldAs(call, returned)
                    )
                )
                .ToList();
            if (held.Count > 0)
            {
                file.Update(
                    file.Root.ReplaceNodes(
                        held,
                        static (_, call) => call.WithAdditionalAnnotations(PipelineSyntax.HeldAsReturned)
                    )
                );
            }
        }
    }

    /// <summary>
    /// Doc comment references to the previews' API that the current one lacks become code spans: a builder method in
    /// the current vocabulary, as <c>&lt;see cref="PipelineBuilder.Finally"/&gt;</c> becomes
    /// <c>&lt;c&gt;Stage&lt;/c&gt;</c>, and a removed type as it is written.
    /// </summary>
    public static void RewriteDocReferences(CSharpFile file, PipelineTypeNames names, List<Finding> findings)
    {
        if (!CSharpFileIndex.Of(file.Root).HasXmlCref)
            return;
        var replacements = new Dictionary<XmlNodeSyntax, XmlNodeSyntax>();
        var crefs = file
            .Root.DescendantNodes(
                static node => !node.HasAnnotation(PipelineSyntax.LeftAsItIs),
                descendIntoTrivia: true
            )
            .OfType<XmlCrefAttributeSyntax>();
        foreach (var attribute in crefs)
        {
            var text = attribute.Cref switch
            {
                QualifiedCrefSyntax
                {
                    Container: var container,
                    Member: NameMemberCrefSyntax { Name: SimpleNameSyntax member }
                }
                    when PreviewPipelineApi.IsBuilderMethod(member.Identifier.ValueText)
                        && PipelineSyntax.IsBuilder(container) =>
                    PreviewPipelineApi.RemovedBuilderMethods.GetValueOrDefault(member.Identifier.ValueText)
                        ?? member.Identifier.ValueText,
                var cref
                    when cref.DescendantNodesAndSelf()
                        .OfType<IdentifierNameSyntax>()
                        .Any(identifier =>
                            PreviewPipelineApi.RemovedTypes.ContainsKey(identifier.Identifier.ValueText)
                            && names.IsAltinn(identifier)
                        ) => cref.ToString(),
                _ => null,
            };
            if (text is null)
                continue;

            switch (attribute.Parent)
            {
                case XmlEmptyElementSyntax { Name.LocalName.ValueText: "see" or "seealso" } element:
                    replacements[element] = CodeSpan([SyntaxFactory.XmlText(text)]).WithTriviaFrom(element);
                    break;
                case XmlElementStartTagSyntax
                {
                    Name.LocalName.ValueText: "see" or "seealso",
                    Parent: XmlElementSyntax element,
                }:
                    replacements[element] = CodeSpan(element.Content).WithTriviaFrom(element);
                    break;
            }
        }

        if (replacements.Count == 0)
            return;

        file.Update(file.Root.ReplaceNodes(replacements.Keys, (original, _) => replacements[original]));
        findings.Add(
            Finding.Changed(
                "csharp.rewrite.preview.docReferences",
                $"{file.Path}: doc comments name the previews' pipeline API, which the current one does not have, "
                    + "in code spans instead of references, with Finally as Stage and HandleReplies and ConcludeOnReplies "
                    + "as ExternalStage.",
                [new Evidence(file.Path)]
            )
        );
    }

    /// <summary>
    /// Makes the renames that mean the same wherever they stand, and reports them per file, with each call
    /// <see cref="MarkHeldResults"/> marked.
    /// </summary>
    public static void RenameEverywhere(CSharpFile file, PipelineTypeNames names, List<Finding> findings)
    {
        var index = CSharpFileIndex.Of(file.Root);
        if (!index.HasAnyIdentifier(_renameTriggers) && !index.HasXmlCref)
            return;
        var rewriter = new RenameRewriter(file, names);
        var renamed = PipelineMethodRewriter.Kept(rewriter.Visit(file.Root), file.Root);
        foreach (var call in rewriter.Left)
        {
            findings.Add(
                Finding.Manual(
                    "csharp.rewrite.preview.heldResult",
                    $"{call.Location.Format()}: {call.Type}.{call.Member} returned the {call.ReturnType} this code holds, so it was left as "
                        + $"it is. {call.Type}.{call.Replacement} returns a {call.Type}: keep what you read "
                        + "from the result in a variable of its own.",
                    [call.Location.Evidence($"{call.Type}.{call.Member}")]
                )
            );
        }

        if (rewriter.Renamed.Count == 0)
            return;

        file.Update(renamed);
        findings.Add(
            Finding.Changed(
                "csharp.rewrite.preview.rename",
                $"{file.Path}: {string.Join(", ", rewriter.Renamed.Select(static s => s.Description).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal))}, as the current API names them.",
                [.. rewriter.Renamed.Select(static s => s.Location.Evidence(s.Symbol)).Distinct()]
            )
        );
    }

    /// <summary>
    /// Reports what still names the previews' API with its file and line: a removed type, a renamed or removed type
    /// or a renamed member in code a directive disables, and a renamed member read or parameter named where the
    /// upgrade cannot tell whether it is the App library's. A method reported as a whole is skipped.
    /// </summary>
    public static void ReportLeftovers(CSharpFile file, PipelineTypeNames names, List<Finding> findings)
    {
        var index = CSharpFileIndex.Of(file.Root);
        if (!index.HasAnyIdentifier(_leftoverTriggers) && !index.HasDisabledText)
            return;
        var found = new HashSet<(PipelinePlace Location, string Symbol, string Text)>();
        bool Visible(SyntaxNode node) => !node.HasAnnotation(PipelineSyntax.LeftAsItIs);
        var nodes = file.Root.DescendantNodes(Visible).ToList();
        var identifiers = nodes.OfType<IdentifierNameSyntax>().ToList();
        foreach (var identifier in identifiers)
        {
            var name = identifier.Identifier.ValueText;
            if (
                PreviewPipelineApi.RemovedTypes.TryGetValue(name, out var replacement)
                && PipelineSyntax.IsTypeReference(identifier)
                && names.IsAltinn(identifier)
            )
            {
                found.Add((file.At(identifier), name, $"{name} was removed. {replacement}."));
            }
            else if (
                PreviewPipelineApi.CreatedByFactories.TryGetValue(name, out var instead)
                && PipelineSyntax.IsTypeReference(identifier)
                && !PipelineSyntax.InTypeTest(identifier)
                && names.IsAltinn(identifier)
            )
            {
                found.Add(
                    (
                        file.At(identifier),
                        name,
                        $"if this creates or holds a {name}, it has no public constructor now. {instead}."
                    )
                );
            }
        }

        foreach (
            var disabled in file
                .Root.DescendantTrivia(Visible)
                .Where(static t => t.IsKind(SyntaxKind.DisabledTextTrivia))
        )
        {
            foreach (Match match in PreviewPipelineApi.MemberOrType.Matches(disabled.ToString()))
            {
                found.Add(
                    PreviewPipelineApi.DisabledReference(file.AtPosition(disabled.SpanStart + match.Index), match.Value)
                );
            }
        }

        bool Named(string typeName) => identifiers.Any(identifier => identifier.Identifier.ValueText == typeName);
        foreach (var rename in PreviewPipelineApi.RenamedMembers.Where(static rename => rename.OnInstance))
        {
            if (!Named(rename.Type))
                continue;

            foreach (var node in nodes)
            {
                var reads = node switch
                {
                    MemberAccessExpressionSyntax access when access.Name.Identifier.ValueText == rename.Member =>
                        IsOfAltinnType(access.Expression, rename.Type, names),
                    SubpatternSyntax { NameColon.Name.Identifier.ValueText: var member } subpattern
                        when member == rename.Member => Matches(subpattern, rename.Type, names),
                    _ => false,
                };
                if (reads != false)
                {
                    found.Add(
                        (
                            file.At(node),
                            $"{rename.Type}.{rename.Member}",
                            $"if this reads {rename.Type}.{rename.Member}, it is {rename.Renamed} now."
                        )
                    );
                }
            }
        }

        foreach (var rename in PreviewPipelineApi.RenamedParameters)
        {
            if (!Named(rename.Type))
                continue;

            foreach (var argument in nodes.OfType<ArgumentSyntax>())
            {
                if (
                    argument is { NameColon.Name.Identifier.ValueText: var parameter, Parent.Parent: { } call }
                    && parameter == rename.Parameter
                    && Calls(call, rename, names) != false
                )
                {
                    found.Add(
                        (
                            file.At(argument),
                            $"{rename.Type}.{rename.Method}",
                            $"if this calls {rename.Type}.{rename.Method}, its {rename.Parameter}: is {rename.Renamed}: now."
                        )
                    );
                }
            }
        }

        foreach (
            var entry in found
                .OrderBy(static item => item.Location.Line)
                .ThenBy(static item => item.Text, StringComparer.CurrentCulture)
        )
        {
            findings.Add(
                Finding.Manual(
                    "csharp.rewrite.preview.references",
                    $"{entry.Location.Format()}: {entry.Text}",
                    [entry.Location.Evidence(entry.Symbol)]
                )
            );
        }
    }

    private sealed class RenameRewriter(CSharpFile file, PipelineTypeNames names)
        : CSharpSyntaxRewriter(visitIntoStructuredTrivia: true)
    {
        public List<(PipelinePlace Location, string Symbol, string Description)> Renamed { get; } = [];

        public List<(
            PipelinePlace Location,
            string Type,
            string Member,
            string Replacement,
            string ReturnType
        )> Left { get; } = [];

        public override SyntaxNode? Visit(SyntaxNode? node) =>
            node?.HasAnnotation(PipelineSyntax.LeftAsItIs) == true ? node : base.Visit(node);

        public override SyntaxNode? VisitIdentifierName(IdentifierNameSyntax node)
        {
            if (
                PreviewPipelineApi.RenamedTypes.TryGetValue(node.Identifier.ValueText, out var renamed)
                && PipelineSyntax.IsTypeReference(node)
                && names.IsAltinn(node)
            )
            {
                var symbol = node.Identifier.ValueText;
                Renamed.Add((file.At(node), symbol, $"{symbol} is {renamed}"));
                return node.WithIdentifier(SyntaxFactory.Identifier(renamed).WithTriviaFrom(node.Identifier));
            }

            return base.VisitIdentifierName(node);
        }

        public override SyntaxNode? VisitMemberAccessExpression(MemberAccessExpressionSyntax node)
        {
            var visited = (MemberAccessExpressionSyntax?)base.VisitMemberAccessExpression(node) ?? node;
            var member = node.Name.Identifier.ValueText;
            foreach (var rename in PreviewPipelineApi.RenamedMembers.Where(rename => rename.Member == member))
            {
                var matches = rename.OnInstance
                    ? IsOfAltinnType(node.Expression, rename.Type, names) == true
                    : PipelineSyntax.NamesAltinnType(node.Expression, rename.Type, names);
                if (!matches)
                    continue;

                if (
                    rename.Returned is { } returned
                    && node.Parent is InvocationExpressionSyntax call
                    && call.Expression == node
                    && call.HasAnnotation(PipelineSyntax.HeldAsReturned)
                )
                {
                    Left.Add((file.At(call), rename.Type, rename.Member, rename.Renamed, returned));
                    return visited;
                }

                var symbol = $"{rename.Type}.{rename.Member}";
                Renamed.Add((file.At(node), symbol, $"{symbol} is {rename.Renamed}"));
                return visited.WithName(SyntaxFactory.IdentifierName(rename.Renamed).WithTriviaFrom(visited.Name));
            }

            return visited;
        }

        public override SyntaxNode? VisitQualifiedCref(QualifiedCrefSyntax node)
        {
            var visited = (QualifiedCrefSyntax?)base.VisitQualifiedCref(node) ?? node;
            if (node.Member is not NameMemberCrefSyntax { Name: IdentifierNameSyntax member })
                return visited;

            foreach (var (type, from, to, _, _) in PreviewPipelineApi.RenamedMembers)
            {
                if (member.Identifier.ValueText == from && PipelineSyntax.NamesAltinnType(node.Container, type, names))
                {
                    var symbol = $"{type}.{from}";
                    Renamed.Add((file.At(node), symbol, $"{symbol} is {to}"));
                    return visited.WithMember(
                        SyntaxFactory.NameMemberCref(SyntaxFactory.IdentifierName(to)).WithTriviaFrom(visited.Member)
                    );
                }
            }

            return visited;
        }

        public override SyntaxNode? VisitArgument(ArgumentSyntax node)
        {
            var visited = (ArgumentSyntax?)base.VisitArgument(node) ?? node;
            if (
                node is { NameColon: { } nameColon, Parent.Parent: { } call }
                && PreviewPipelineApi.RenamedParameters.FirstOrDefault(rename =>
                    rename.Parameter == nameColon.Name.Identifier.ValueText && Calls(call, rename, names) == true
                )
                    is { } renamed
            )
            {
                Renamed.Add(
                    (
                        file.At(node),
                        $"{renamed.Type}.{renamed.Method}",
                        $"{renamed.Method}'s {renamed.Parameter} is {renamed.Renamed}"
                    )
                );
                return visited.WithNameColon(nameColon.Rename(renamed.Renamed));
            }

            return visited;
        }

        public override SyntaxNode? VisitSubpattern(SubpatternSyntax node)
        {
            var visited = (SubpatternSyntax?)base.VisitSubpattern(node) ?? node;
            if (
                node.NameColon is { } nameColon
                && PreviewPipelineApi.RenamedMembers.FirstOrDefault(rename =>
                    rename.OnInstance
                    && rename.Member == nameColon.Name.Identifier.ValueText
                    && Matches(node, rename.Type, names) == true
                )
                    is { } renamed
            )
            {
                var symbol = $"{renamed.Type}.{renamed.Member}";
                Renamed.Add((file.At(node), symbol, $"{symbol} is {renamed.Renamed}"));
                return visited.WithNameColon(nameColon.Rename(renamed.Renamed));
            }

            return visited;
        }
    }

    private static bool? Calls(SyntaxNode call, PreviewParameterRename rename, PipelineTypeNames names)
    {
        if (call is ObjectCreationExpressionSyntax creation)
            return rename.Method == rename.Type && PipelineSyntax.NamesAltinnType(creation.Type, rename.Type, names);

        if (call is not InvocationExpressionSyntax invocation)
            return false;

        if (AppLibrary.Call(invocation) is var (receiver, name))
            return name.Identifier.ValueText == rename.Method ? IsOfAltinnType(receiver, rename.Type, names) : false;

        return false;
    }

    private static bool? Matches(SubpatternSyntax subpattern, string typeName, PipelineTypeNames names)
    {
        if (subpattern is not { NameColon: not null, Parent.Parent: RecursivePatternSyntax pattern })
            return null;

        if (pattern.Type is { } type)
            return PipelineSyntax.NamesAltinnType(type, typeName, names);

        return PatternInput(pattern) is { } input ? IsOfAltinnType(input, typeName, names) : null;
    }

    private static ExpressionSyntax? PatternInput(PatternSyntax pattern)
    {
        SyntaxNode node = pattern;
        while (node.Parent is BinaryPatternSyntax or UnaryPatternSyntax or ParenthesizedPatternSyntax)
            node = node.Parent;

        return node.Parent switch
        {
            IsPatternExpressionSyntax match => match.Expression,
            SwitchExpressionArmSyntax { Parent: SwitchExpressionSyntax switchExpression } =>
                switchExpression.GoverningExpression,
            CasePatternSwitchLabelSyntax { Parent.Parent: SwitchStatementSyntax switchStatement } =>
                switchStatement.Expression,
            _ => null,
        };
    }

    private static bool? IsOfAltinnType(ExpressionSyntax expression, string typeName, PipelineTypeNames names)
    {
        IdentifierNameSyntax name;
        switch (PipelineSyntax.Unwrap(expression))
        {
            case ThisExpressionSyntax or BaseExpressionSyntax:
                return false;
            case IdentifierNameSyntax identifier:
                name = identifier;
                break;
            case MemberAccessExpressionSyntax
            {
                Expression: ThisExpressionSyntax,
                Name: IdentifierNameSyntax identifier
            }:
                name = identifier;
                break;
            default:
                return null;
        }

        if (
            PipelineSyntax.DeclaredTypes(name) is not { } declared
            || declared.Any(static type => type is null || type.IsVar)
        )
        {
            return null;
        }

        var altinn = declared
            .OfType<TypeSyntax>()
            .Select(type => PipelineSyntax.NamesAltinnType(PipelineSyntax.Unnullable(type), typeName, names))
            .Distinct()
            .ToList();
        return altinn is [var single] ? single : null;
    }

    private static bool IsHeldAs(InvocationExpressionSyntax call, string typeName)
    {
        ExpressionSyntax direct = call;
        while (direct.Parent is ParenthesizedExpressionSyntax parenthesized)
            direct = parenthesized;

        // What the value goes into, through parentheses and the branches of a conditional or switch.
        ExpressionSyntax value = direct;
        while (
            value.Parent switch
            {
                ParenthesizedExpressionSyntax parenthesized => (ExpressionSyntax)parenthesized,
                ConditionalExpressionSyntax conditional when conditional.Condition != value => conditional,
                SwitchExpressionArmSyntax { Parent: SwitchExpressionSyntax switchExpression } arm
                    when arm.Expression == value => switchExpression,
                _ => null,
            }
                is { } outer
        )
        {
            value = outer;
        }

        bool Names(TypeSyntax? type) =>
            type is null
            || type.IsVar
            || type.DescendantNodesAndSelf()
                .OfType<IdentifierNameSyntax>()
                .Any(n => n.Identifier.ValueText == typeName);

        return value.Parent switch
        {
            MemberAccessExpressionSyntax access => access.Expression == value,
            ConditionalAccessExpressionSyntax access => access.Expression == value,
            EqualsValueClauseSyntax
            {
                Parent: VariableDeclaratorSyntax { Parent: VariableDeclarationSyntax declaration }
            } => Names(declaration.Type),
            EqualsValueClauseSyntax { Parent: PropertyDeclarationSyntax property } => Names(property.Type),
            AssignmentExpressionSyntax { Left: IdentifierNameSyntax target } assignment
                when assignment.Right == value => PipelineSyntax.DeclaredTypes(target)?.Any(Names) == true,
            ArgumentSyntax
            {
                Parent.Parent: InvocationExpressionSyntax
                {
                    Expression: MemberAccessExpressionSyntax
                    {
                        Name: IdentifierNameSyntax { Identifier.ValueText: "FromResult" }
                    },
                },
            } => value == direct,
            ReturnStatementSyntax or ArrowExpressionClauseSyntax => PipelineSyntax.OwningFunction(value) switch
            {
                MethodDeclarationSyntax method => Names(method.ReturnType),
                LocalFunctionStatementSyntax local => Names(local.ReturnType),
                _ => false,
            },
            _ => false,
        };
    }

    private static XmlElementSyntax CodeSpan(SyntaxList<XmlNodeSyntax> content) =>
        SyntaxFactory.XmlElement(
            SyntaxFactory.XmlElementStartTag(SyntaxFactory.XmlName("c")),
            content,
            SyntaxFactory.XmlElementEndTag(SyntaxFactory.XmlName("c"))
        );
}
