using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Altinn.Studio.Cli.Upgrade.v8Tov9.CSharpApiMigration;

/// <summary>
/// Deletes <c>IPdfFormatter</c> implementations that cannot change the PDF, so that
/// <see cref="RemovedPdfFormatterDetector"/> only reports the ones with logic to port. That is a class
/// that is never registered, or one whose <c>FormatPdf</c> returns the layout settings unchanged, which
/// goes with its registrations.
/// </summary>
/// <remarks>
/// Only a class that is alone in its file and referred to nowhere else is deleted. Using directives of
/// namespaces left empty are removed too. Finding those takes a compilation, so without one this does
/// nothing: an app is expected to compile on v8 before it moves to v9. Nor does it for an app with code
/// excluded by a preprocessor condition, which the compilation does not see.
/// </remarks>
internal sealed class UnusedPdfFormatterMigration
{
    private const string InterfaceName = "Altinn.App.Core.Features.IPdfFormatter";

    private readonly CSharpSourceScanner _scanner;

    public UnusedPdfFormatterMigration(CSharpSourceScanner scanner)
    {
        _scanner = scanner;
    }

    public MigrationResult Migrate()
    {
        if (
            _scanner.UnsupportedEncoding.Count > 0
            || _scanner.Files.Any(static file =>
                file.Root.DescendantTrivia().Any(static trivia => trivia.IsKind(SyntaxKind.DisabledTextTrivia))
            )
        )
        {
            return new MigrationResult();
        }

        var removals = _scanner.Files.Select(FindRemoval).OfType<Removal>().ToList();
        while (removals.Count > 0)
        {
            var removedFiles = removals.Select(static r => r.File).ToHashSet();
            var removedTypes = removals.Select(static r => (ISymbol)r.Type).ToHashSet(SymbolEqualityComparer.Default);
            var planned = removals
                .SelectMany(static r => r.Registrations)
                .Concat(
                    _scanner
                        .Files.Where(f => !removedFiles.Contains(f))
                        .SelectMany(f => EmptiedImports(f, removedTypes))
                )
                .GroupBy(static line => line.File)
                .Select(group =>
                    (
                        File: group.Key,
                        Root: RemoveLines(group.Key.Root, group.Select(static line => line.Node).ToList())
                    )
                )
                .ToList();

            var blocked = planned
                .Where(edit =>
                    !edit.File.IsUtf8
                    && !AsciiSourceEdits.TryRewrite(
                        edit.File.Path,
                        edit.File.Content,
                        edit.File.Root.SyntaxTree,
                        edit.Root,
                        out _
                    )
                )
                .ToList();
            if (blocked.Count > 0)
            {
                foreach (var edit in blocked)
                {
                    // Records the deduplicated v9.csharp.encoding finding without modifying the file.
                    _scanner.Update(edit.File, edit.Root);
                }

                var blockedFiles = blocked.Select(static edit => edit.File).ToHashSet();
                var blockedNamespaces = blockedFiles
                    .SelectMany(file =>
                        file.Root.DescendantNodes().OfType<UsingDirectiveSyntax>().Select(u => u.Name?.ToString())
                    )
                    .OfType<string>()
                    .ToHashSet(StringComparer.Ordinal);
                var before = removals.Count;
                removals.RemoveAll(removal =>
                    removal.Registrations.Any(reg => blockedFiles.Contains(reg.File))
                    || blockedNamespaces.Contains(removal.Type.ContainingNamespace.ToDisplayString())
                );
                if (removals.Count == before)
                {
                    return new MigrationResult();
                }

                continue;
            }

            var findings = new List<UpgradeFinding>();
            foreach (var removal in removals)
            {
                var registrations = removal.Registrations.Select(static r => r.File.At(r.Node)).ToArray();
                var message =
                    registrations.Length == 0
                        ? $"Deleted {removal.File.RelativePath}: {removal.Type.Name} was never registered, so it never ran"
                        : $"Deleted {removal.File.RelativePath}: {removal.Type.Name} returned the layout settings unchanged. "
                            + "Also removed its registration in "
                            + string.Join(", ", registrations.Select(static r => r.Format()));
                findings.Add(
                    UpgradeFinding.Changed(
                        "csharp.rewrite.removeUnusedFormatter",
                        message,
                        [
                            UpgradeEvidence.File(removal.File.EvidencePath, 0, removal.Type.Name),
                            .. registrations.Select(at => at.Evidence(removal.Type.Name)),
                        ]
                    )
                );
            }

            foreach (var edit in planned)
            {
                _scanner.Update(edit.File, edit.Root);
            }

            foreach (var removal in removals)
            {
                _scanner.Remove(removal.File);
            }

            return new MigrationResult(findings: findings);
        }

        return new MigrationResult();
    }

    private Removal? FindRemoval(ScannedCSharpFile file)
    {
        if (
            !file.IsUtf8
            || file.SemanticModel is not { } model
            || Declarations(file.Root.Members).ToList()
                is not [ClassDeclarationSyntax { BaseList.Types.Count: 1 } declaration]
            || model.GetDeclaredSymbol(declaration) is not { DeclaringSyntaxReferences.Length: 1 } type
            || !type.Interfaces.Any(IsPdfFormatter)
        )
        {
            return null;
        }

        var registrations = new List<Line>();
        foreach (var other in _scanner.Files.Where(other => other != file))
        {
            foreach (var name in other.Root.DescendantNodes().OfType<SimpleNameSyntax>())
            {
                if (name.Identifier.Text != type.Name)
                {
                    continue;
                }

                // A name that does not bind might be this class, so it keeps the class too.
                var symbol = other.SemanticModel?.GetSymbolInfo(name).Symbol;
                if (symbol is not null && !SymbolEqualityComparer.Default.Equals(symbol, type))
                {
                    continue;
                }

                if (symbol is null || RegistrationOf(name, other) is not { } registration)
                {
                    return null;
                }

                registrations.Add(registration);
            }
        }

        return registrations.Count == 0 || ReturnsLayoutSettingsUnchanged(declaration)
            ? new Removal(file, type, registrations)
            : null;
    }

    /// <summary>Everything deleting the file would delete, such as classes, delegates and top-level statements.</summary>
    private static IEnumerable<MemberDeclarationSyntax> Declarations(SyntaxList<MemberDeclarationSyntax> members) =>
        members.SelectMany(member => member is BaseNamespaceDeclarationSyntax ns ? Declarations(ns.Members) : [member]);

    /// <summary>
    /// The statement <c>services.AddTransient&lt;IPdfFormatter, X&gt;();</c> that <paramref name="name"/> is
    /// the <c>X</c> of.
    /// </summary>
    private static Line? RegistrationOf(SimpleNameSyntax name, ScannedCSharpFile file) =>
        name.Parent
            is TypeArgumentListSyntax
            {
                Arguments: [var service, var implementation],
                Parent: GenericNameSyntax { Identifier.Text: "AddTransient" } method,
            }
        && implementation == name
        && method.Parent is MemberAccessExpressionSyntax { Parent: InvocationExpressionSyntax invocation } access
        && access.Name == method
        && invocation
            is { ArgumentList.Arguments.Count: 0, Parent: ExpressionStatementSyntax { Parent: BlockSyntax } statement }
        && file.SemanticModel?.GetSymbolInfo(service).Symbol is INamedTypeSymbol serviceType
        && IsPdfFormatter(serviceType)
            ? new Line(file, statement)
            : null;

    /// <summary>
    /// Whether the class has nothing but a <c>FormatPdf</c> that returns its first parameter, as is or through
    /// <c>Task.FromResult</c>, awaited or not. A constructor or field could have an effect of its own.
    /// </summary>
    private static bool ReturnsLayoutSettingsUnchanged(ClassDeclarationSyntax declaration) =>
        declaration.Members is [MethodDeclarationSyntax { ParameterList.Parameters: [var parameter, _] } method]
        && Returns(
            method switch
            {
                { ExpressionBody: { } body } => body.Expression,
                { Body.Statements: [ReturnStatementSyntax { Expression: { } expression }] } => expression,
                _ => null,
            },
            parameter.Identifier.Text
        );

    private static bool Returns(ExpressionSyntax? expression, string parameterName) =>
        expression switch
        {
            AwaitExpressionSyntax awaited => Returns(awaited.Expression, parameterName),
            InvocationExpressionSyntax
            {
                Expression: MemberAccessExpressionSyntax
                {
                    Expression: IdentifierNameSyntax { Identifier.Text: "Task" },
                    Name.Identifier.Text: "FromResult",
                },
                ArgumentList.Arguments: [var argument],
            } => Returns(argument.Expression, parameterName),
            IdentifierNameSyntax identifier => identifier.Identifier.Text == parameterName,
            _ => false,
        };

    /// <summary>Using directives of namespaces that have nothing left in them once the types are deleted.</summary>
    private static IEnumerable<Line> EmptiedImports(ScannedCSharpFile file, IReadOnlySet<ISymbol> removedTypes)
    {
        if (file.SemanticModel is not { } model)
        {
            yield break;
        }

        foreach (var directive in file.Root.DescendantNodes().OfType<UsingDirectiveSyntax>())
        {
            if (
                directive.Name is { } name
                && model.GetSymbolInfo(name).Symbol is INamespaceSymbol ns
                && !HasAnythingLeft(ns, removedTypes)
            )
            {
                yield return new Line(file, directive);
            }
        }
    }

    /// <summary>Whether the namespace has types left, the referenced assemblies' included.</summary>
    private static bool HasAnythingLeft(INamespaceSymbol ns, IReadOnlySet<ISymbol> removedTypes) =>
        ns.GetTypeMembers().Any(type => !removedTypes.Contains(type))
        || ns.GetNamespaceMembers().Any(child => HasAnythingLeft(child, removedTypes));

    /// <summary>Removes nodes that have lines of their own, keeping comments on the lines above them.</summary>
    private static CompilationUnitSyntax RemoveLines(CompilationUnitSyntax root, IReadOnlyList<SyntaxNode> nodes)
    {
        root = root.TrackNodes(nodes);
        foreach (var original in nodes)
        {
            var node = Current(root, original);
            var leading = node.GetLeadingTrivia();
            var options = SyntaxRemoveOptions.KeepNoTrivia;
            if (
                leading.Any(static t => !t.IsKind(SyntaxKind.WhitespaceTrivia) && !t.IsKind(SyntaxKind.EndOfLineTrivia))
            )
            {
                // The comments stay, but not the node's indentation, which would double the next line's.
                var indentation = leading
                    .Reverse()
                    .TakeWhile(static t => t.IsKind(SyntaxKind.WhitespaceTrivia))
                    .Count();
                root = root.ReplaceNode(node, node.WithLeadingTrivia(leading.Take(leading.Count - indentation)));
                node = Current(root, original);
                options = SyntaxRemoveOptions.KeepLeadingTrivia;
            }

            root = root.RemoveNode(node, options) ?? throw new InvalidOperationException("Failed to remove a line");
        }

        return root;
    }

    private static SyntaxNode Current(CompilationUnitSyntax root, SyntaxNode original) =>
        root.GetCurrentNode(original) ?? throw new InvalidOperationException("Failed to track a line");

    private static bool IsPdfFormatter(INamedTypeSymbol type) => type.ToDisplayString() == InterfaceName;

    private sealed record Removal(ScannedCSharpFile File, INamedTypeSymbol Type, IReadOnlyList<Line> Registrations);

    private sealed record Line(ScannedCSharpFile File, SyntaxNode Node);
}
