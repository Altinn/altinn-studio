using Altinn.Studio.Cli.Upgrade.Forms;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using static Altinn.Studio.Cli.Upgrade.V8ToV9.RemovableHook;
using static Microsoft.CodeAnalysis.CSharp.SyntaxFactory;

namespace Altinn.Studio.Cli.Upgrade.V8ToV9.Hooks;

/// <summary>Keep edits local until it is known whether the mutator can reach this method.
/// A caller outside the workflow can invalidate a whole chain of edits.</summary>
internal sealed class MethodPlan
{
    public Body Body { get; }
    public List<Route> Routes { get; }
    public Entry Entry => Routes[0].Start;
    public CSharpFile File => Body.File;
    public IMethodSymbol Method => Body.Method;
    public string Name => Body.Name;
    public string Mutator { get; }
    public bool NeedsMutator { get; set; }
    public bool Async => Method.IsAsync;
    public string Ending => MethodBody.LineEnding(Body.File.Root);
    public List<Storage> Calls { get; }
    public List<Storage> Moved { get; } = [];
    public List<Storage> Refused { get; } = [];
    public bool Changed => _edits.Count + _lines.Count > 0;
    public bool Root => Routes.Any(r => r.Depth == 0 && !r.Start.Creation);
    private readonly Changes _changes;
    private readonly HashSet<string> _names;
    private readonly Dictionary<SyntaxNode, Func<SyntaxNode, SyntaxNode>> _edits = [];
    private readonly Dictionary<StatementSyntax, StatementSyntax[]> _lines = [];
    private readonly List<(SyntaxNode At, string Text, FindingKind Kind, bool OnMove)> _reports = [];

    public MethodPlan(Body body, List<Route> routes, Changes changes)
    {
        Body = body;
        Routes = routes;
        _changes = changes;
        _names = body.Declaration.DescendantTokens().Select(t => t.ValueText).ToHashSet(StringComparer.Ordinal);
        Mutator = routes.FirstOrDefault(r => r.Depth == 0 && r.Start.Service) is { } service
            ? $"{service.Start.Input.Name}.InstanceDataMutator"
            : Fresh("dataMutator");
        Calls = body.Calls.OrderBy(c => c.Node.SpanStart).ToList();
    }

    public string Fresh(string name)
    {
        var candidate = name;
        int index = 2;
        while (!_names.Add(candidate))
            candidate = name + index++;
        return candidate;
    }

    /// <summary>The namespaces of the types the edits write, which the file must import when they are made.</summary>
    public SortedSet<string> Imports { get; } = new(StringComparer.Ordinal);

    public string Type(string fullName, SyntaxNode site) =>
        Written(TypeNames.Written(fullName, site, Body.File.Semantics, _changes.Names)).ToString();

    public TypeSyntax Written(WrittenType type)
    {
        if (type.Import is { } @namespace)
            Imports.Add(@namespace);
        return type.Name;
    }

    public void Warn(SyntaxNode at, string text, bool onMove = false) =>
        _reports.Add((at, text, FindingKind.Warning, onMove));

    public void Manual(SyntaxNode at, string text, bool onMove = false) =>
        _reports.Add((at, text, FindingKind.Manual, onMove));

    // A blocked helper still needs diagnostics about the original calls.
    public void DiscardEdits()
    {
        _reports.RemoveAll(r => r.OnMove);
        _edits.Clear();
        _lines.Clear();
        _retained.Clear();
        Imports.Clear();
        Moved.Clear();
        NeedsMutator = false;
    }

    public void Report()
    {
        foreach (var (at, text, kind, _) in _reports.Distinct())
            _changes.Report(File, at, kind, text);
    }

    public void Move(Storage call, string text, bool needsMutator = true)
    {
        Moved.Add(call);
        NeedsMutator |= needsMutator;
        if (text.Length > 0)
            Warn(call.Node, text, onMove: true);
    }

    public void Replace(SyntaxNode target, Func<SyntaxNode, SyntaxNode> replace) => _edits[target] = replace;

    public void Expression(ExpressionSyntax target, string code) =>
        Replace(target, _ => ParseExpression(code).WithTriviaFrom(target));

    public void Lines(StatementSyntax statement, params string[] lines) =>
        _lines[statement] = lines.Select(line => ParseStatement(line)).ToArray();

    private readonly HashSet<SyntaxNode> _retained = [];

    public string Keep(SyntaxNode expression)
    {
        _retained.Add(expression);
        return expression.ToString();
    }

    public bool Removed(SyntaxNode node)
    {
        foreach (var ancestor in node.AncestorsAndSelf())
        {
            if (
                ancestor is not ArgumentListSyntax && _edits.ContainsKey(ancestor)
                || ancestor is StatementSyntax line && _lines.ContainsKey(line)
            )
                return true;
            if (_retained.Contains(ancestor))
                return false;
        }
        return false;
    }

    public string Receiver(ExpressionSyntax expression)
    {
        var source = Keep(expression);
        return
            expression
                is AwaitExpressionSyntax
                    or CastExpressionSyntax
                    or BinaryExpressionSyntax
                    or ConditionalExpressionSyntax
            ? $"({source})"
            : source;
    }

    public bool Uses(ISymbol symbol) =>
        Body
            .Declaration.DescendantNodes()
            .OfType<IdentifierNameSyntax>()
            .Any(n =>
                n.Identifier.ValueText == symbol.Name
                && !Removed(n)
                && Same(Body.File.Semantics?.GetSymbolInfo(n).Symbol, symbol)
            );

    // A staged write can still contain an app call whose arguments are changed later,
    // or a read moved to the mutator. Apply those edits to the retained expressions too.
    public StatementSyntax[] Statements(SyntaxNode source, IEnumerable<StatementSyntax> statements)
    {
        var nested = _edits
            .Where(e =>
                e.Key != source && source.Span.Contains(e.Key.Span) && e.Key is ExpressionSyntax or ArgumentListSyntax
            )
            .ToList();
        if (nested.Count == 0)
            return [.. statements];
        return statements
            .Select(statement =>
            {
                var edits = new Dictionary<SyntaxNode, Func<SyntaxNode, SyntaxNode>>();
                foreach (
                    var candidate in statement.DescendantNodes().Where(n => n is ExpressionSyntax or ArgumentListSyntax)
                )
                {
                    foreach (var (original, replace) in nested)
                    {
                        if (!AreEquivalent(candidate, original))
                            continue;
                        if (original is ArgumentListSyntax && !AreEquivalent(candidate.Parent, original.Parent))
                            continue;
                        edits[candidate] = replace;
                        break;
                    }
                }
                return statement.ReplaceNodes(edits.Keys, (old, current) => edits[old](current).WithTriviaFrom(old));
            })
            .ToArray();
    }

    public MethodDeclarationSyntax Apply(MethodDeclarationSyntax declaration)
    {
        if (!Changed)
            return declaration;
        var tracked = declaration.TrackNodes(_edits.Keys.Concat(_lines.Keys));
        foreach (var (node, replace) in _edits.OrderBy(pair => pair.Key.Span.Length))
        {
            if (tracked.GetCurrentNode(node) is { } current)
                tracked = tracked.ReplaceNode(current, replace(current));
        }
        foreach (var (target, staged) in _lines.OrderByDescending(pair => pair.Key.SpanStart))
        {
            if (tracked.GetCurrentNode(target) is not { } current)
                continue;
            var lines = Statements(target, staged);
            if (current.Parent is not (BlockSyntax or SwitchSectionSyntax) && lines.Length != 1)
            {
                tracked = tracked.ReplaceNode(current, Block(lines).WithTriviaFrom(current));
                continue;
            }
            if (lines.Length == 1)
            {
                tracked = tracked.ReplaceNode(current, lines[0].WithTriviaFrom(current));
                continue;
            }
            if (lines.Length == 0)
            {
                var keep = current
                    .GetLeadingTrivia()
                    .Any(t => t.Kind() is not (SyntaxKind.WhitespaceTrivia or SyntaxKind.EndOfLineTrivia))
                    ? SyntaxRemoveOptions.KeepLeadingTrivia
                    : SyntaxRemoveOptions.KeepNoTrivia;
                tracked = tracked.RemoveNode(current, keep) ?? throw new InvalidOperationException();
                continue;
            }
            var indent = current
                .GetLeadingTrivia()
                .LastOrDefault(t => t.IsKind(SyntaxKind.WhitespaceTrivia))
                .ToString();
            tracked = tracked.ReplaceNode(
                current,
                lines.Select(
                    (line, index) =>
                        line.WithLeadingTrivia(index == 0 ? current.GetLeadingTrivia() : TriviaList(Whitespace(indent)))
                            .WithTrailingTrivia(
                                index == lines.Length - 1 ? current.GetTrailingTrivia() : TriviaList(EndOfLine(Ending))
                            )
                )
            );
        }
        return tracked;
    }
}
