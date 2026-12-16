using Altinn.Studio.Cli.Upgrade.Forms;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Altinn.Studio.Cli.Upgrade.V8ToV9.Hooks;

/// <summary>All symbol queries must finish before any file changes.</summary>
internal sealed class Changes(IReadOnlyList<CSharpFile> files)
{
    public CSharpNames Names { get; } = CSharpNames.Of(files.Select(f => f.Root));
    private readonly List<Finding> _reports = [];
    private readonly Dictionary<CSharpFile, Dictionary<SyntaxNode, Func<SyntaxNode, SyntaxNode>>> _edits = [];
    private readonly Dictionary<SyntaxNode, SyntaxNode> _before = [];

    public void Report(CSharpFile file, SyntaxNode node, FindingKind kind, string message, bool prefix = true)
    {
        var at = CSharpFile.At(file.Path, node, "");
        string text = prefix ? $"{file.Path.Value[4..]}:{at.Line}: {message}" : message;
        const string code = "csharp.processHooks";
        _reports.Add(
            kind switch
            {
                FindingKind.Warning => Finding.Warning(code, text, [at]),
                FindingKind.Info => Finding.Info(code, text, [at]),
                FindingKind.Manual => Finding.Manual(code, text, [at]),
                _ => Finding.Changed(code, text, [at]),
            }
        );
    }

    private readonly HashSet<CSharpFile> _importProcess = [];

    public TypeSyntax ProcessType(CSharpFile file, SyntaxNode at, string name)
    {
        var type = TypeName.Written($"{Contract.Namespace}.{name}", at, file.Semantics, Names, [Contract.Namespace]);
        if (type is IdentifierNameSyntax && !Names.Imports(at, Contract.Namespace))
            _importProcess.Add(file);
        return type;
    }

    public void Retarget(CSharpFile file, TypeSyntax reference, string handler) =>
        Replace(file, reference, ProcessType(file, reference, handler).WithTriviaFrom(reference));

    public void Insert(SyntaxNode at, SyntaxNode node) => _before.Add(at, node);

    public void Replace(CSharpFile file, SyntaxNode at, SyntaxNode replacement) => Replace(file, at, _ => replacement);

    public void Replace(CSharpFile file, SyntaxNode at, Func<SyntaxNode, SyntaxNode> change)
    {
        if (!_edits.TryGetValue(file, out var edits))
            _edits[file] = edits = [];
        edits[at] = edits.TryGetValue(at, out var previous) ? node => change(previous(node)) : change;
    }

    private readonly HashSet<SyntaxNode> _removed = [];

    public void Remove(CSharpFile file, SyntaxNode node)
    {
        _removed.Add(node);
        Replace(file, node, current => current);
    }

    public void Apply(MigrationRun run)
    {
        foreach (var (file, edits) in _edits)
        {
            var root = file.Root;
            var marks = edits
                .Keys.Where(n => _before.ContainsKey(n) || _removed.Contains(n))
                .ToDictionary(node => node, _ => new SyntaxAnnotation());
            root = root.ReplaceNodes(
                edits.Keys,
                (original, current) =>
                {
                    var replacement = edits[original](current);
                    return marks.TryGetValue(original, out var marker)
                        ? replacement.WithAdditionalAnnotations(marker)
                        : replacement;
                }
            );
            foreach (var (target, marker) in marks.Where(pair => _before.ContainsKey(pair.Key)))
                root = root.InsertNodesBefore(root.GetAnnotatedNodes(marker).Single(), [_before[target]]);
            var removed = marks
                .Where(pair => _removed.Contains(pair.Key))
                .Select(pair => root.GetAnnotatedNodes(pair.Value).Single())
                .ToList();
            if (removed.Count > 0)
                root = UnusedPdfFormatters.WithoutLines(root, removed);
            if (_importProcess.Contains(file))
                root = root.AddUsings(UsingDirectives.Create(Contract.Namespace, UsingDirectives.NewLine(root)));
            file.Replace(root);
            run.Report(
                Finding.Changed(
                    "csharp.processHooks",
                    $"Updated process code in {file.Path}.",
                    [new Evidence(file.Path)]
                )
            );
        }
        foreach (
            var report in _reports
                .OrderBy(f => f.Evidence[0].Path.ToString(), StringComparer.Ordinal)
                .ThenBy(f => f.Evidence[0].Line)
        )
            run.Report(report);
    }
}
