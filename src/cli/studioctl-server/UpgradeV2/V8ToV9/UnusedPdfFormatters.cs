using Altinn.Studio.Cli.UpgradeV2.Forms;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Altinn.Studio.Cli.UpgradeV2.V8ToV9;

/// <summary>
/// Deletes <c>IPdfFormatter</c> implementations that cannot change the PDF: one that is never registered, and one whose
/// <c>FormatPdf</c> returns the layout settings it was given, with its registrations. v9 has no <c>IPdfFormatter</c>,
/// so what is left is a formatter with logic that a person has to move.
/// </summary>
/// <remarks>
/// Only a class that is alone in its file and that nothing else in the app refers to is deleted, and a using directive
/// of a namespace that has nothing left in it goes too. Telling every reference to the class from a name that only
/// looks like it takes the compiler, so without the project nothing is deleted. Nor is anything in an app with code a
/// preprocessor condition leaves out, which the compiler does not see.
/// </remarks>
internal sealed class UnusedPdfFormatters : IMigration
{
    private const string Formatter = "Altinn.App.Core.Features.IPdfFormatter";

    public string Id => "csharp.removeUnusedPdfFormatters";
    public string Name => "Unused IPdfFormatter";
    public string CleanMessage => "No IPdfFormatter implementations that can be removed safely";

    public void Define(MigrationBuilder migration)
    {
        var code = migration.Edits(V8Code.Files);
        migration.Runs(run =>
        {
            var files = run.Open(code);
            if (
                files.Any(file =>
                    file.Root.DescendantTrivia().Any(trivia => trivia.IsKind(SyntaxKind.DisabledTextTrivia))
                )
            )
                return;

            var removals = files.Select(file => Find(file, files)).OfType<Removal>().ToList();
            if (removals.Count == 0)
                return;

            var deleted = removals.Select(removal => removal.File).ToHashSet();
            var types = removals.Select(removal => (ISymbol)removal.Type).ToHashSet(SymbolEqualityComparer.Default);
            var lines = removals
                .SelectMany(removal => removal.Registrations)
                .Concat(files.Where(file => !deleted.Contains(file)).SelectMany(file => EmptiedImports(file, types)))
                .GroupBy(line => line.File)
                .Select(group =>
                    (File: group.Key, Root: WithoutLines(group.Key.Root, [.. group.Select(line => line.Node)]))
                )
                .ToList();

            foreach (var removal in removals)
                run.Report(Removed(removal));
            foreach (var (file, root) in lines)
                file.Replace(root);
            foreach (var file in deleted)
                run.Delete(file);
        });
    }

    private sealed record Removal(CSharpFile File, INamedTypeSymbol Type, List<Line> Registrations);

    private sealed record Line(CSharpFile File, SyntaxNode Node);

    // The formatter the file has, when deleting the file deletes nothing else and nothing else needs it.
    private static Removal? Find(CSharpFile file, IReadOnlyList<CSharpFile> files)
    {
        if (
            file.Semantics is not { } semantics
            || Declarations(file.Root.Members).ToList()
                is not [ClassDeclarationSyntax { BaseList.Types.Count: 1 } declaration]
            || semantics.GetDeclaredSymbol(declaration) is not { DeclaringSyntaxReferences.Length: 1 } type
            || !type.Interfaces.Any(IsFormatter)
        )
            return null;

        var registrations = new List<Line>();
        foreach (var other in files)
        {
            if (other == file)
                continue;
            foreach (var name in other.Root.DescendantNodes().OfType<SimpleNameSyntax>())
            {
                if (name.Identifier.Text != type.Name)
                    continue;
                // A name the compiler cannot bind may be this class, and keeps it.
                var symbol = other.Semantics?.GetSymbolInfo(name).Symbol;
                if (symbol is null)
                    return null;
                if (!SymbolEqualityComparer.Default.Equals(symbol, type))
                    continue;
                if (Registration(other, name) is not { } registration)
                    return null;
                registrations.Add(registration);
            }
        }

        return registrations.Count == 0 || ReturnsSettingsUnchanged(declaration)
            ? new Removal(file, type, registrations)
            : null;
    }

    // What deleting the file deletes: types, delegates and top-level statements, in whatever namespace.
    private static IEnumerable<MemberDeclarationSyntax> Declarations(SyntaxList<MemberDeclarationSyntax> members) =>
        members.SelectMany(member =>
            member is BaseNamespaceDeclarationSyntax inner ? Declarations(inner.Members) : [member]
        );

    // The statement services.AddTransient<IPdfFormatter, X>(); that the name is the X of.
    private static Line? Registration(CSharpFile file, SimpleNameSyntax name) =>
        name.Parent
            is TypeArgumentListSyntax
            {
                Arguments: [var service, var implementation],
                Parent: GenericNameSyntax { Identifier.Text: "AddTransient" } method,
            }
        && implementation == name
        && method.Parent is MemberAccessExpressionSyntax { Parent: InvocationExpressionSyntax call } access
        && access.Name == method
        && call
            is { ArgumentList.Arguments.Count: 0, Parent: ExpressionStatementSyntax { Parent: BlockSyntax } statement }
        && file.Semantics?.GetSymbolInfo(service).Symbol is INamedTypeSymbol serviceType
        && IsFormatter(serviceType)
            ? new Line(file, statement)
            : null;

    // Whether the class has nothing but a FormatPdf that gives back its first parameter, as it is or through
    // Task.FromResult, awaited or not. A constructor or a field could do something of its own.
    private static bool ReturnsSettingsUnchanged(ClassDeclarationSyntax declaration) =>
        declaration.Members is [MethodDeclarationSyntax { ParameterList.Parameters: [var settings, _] } method]
        && Returns(
            method switch
            {
                { ExpressionBody: { } body } => body.Expression,
                { Body.Statements: [ReturnStatementSyntax { Expression: { } returned }] } => returned,
                _ => null,
            },
            settings.Identifier.Text
        );

    private static bool Returns(ExpressionSyntax? expression, string parameter) =>
        expression switch
        {
            AwaitExpressionSyntax awaited => Returns(awaited.Expression, parameter),
            InvocationExpressionSyntax
            {
                Expression: MemberAccessExpressionSyntax
                {
                    Expression: IdentifierNameSyntax { Identifier.Text: "Task" },
                    Name.Identifier.Text: "FromResult",
                },
                ArgumentList.Arguments: [var argument],
            } => Returns(argument.Expression, parameter),
            IdentifierNameSyntax name => name.Identifier.Text == parameter,
            _ => false,
        };

    // The using directives of namespaces that have no types left once the formatters are deleted.
    private static IEnumerable<Line> EmptiedImports(CSharpFile file, HashSet<ISymbol> deleted)
    {
        if (file.Semantics is not { } semantics)
            yield break;
        foreach (var directive in file.Root.DescendantNodes().OfType<UsingDirectiveSyntax>())
        {
            if (
                directive.Name is { } name
                && semantics.GetSymbolInfo(name).Symbol is INamespaceSymbol imported
                && !HasTypes(imported, deleted)
            )
                yield return new Line(file, directive);
        }
    }

    // Whether the namespace or one in it has a type that is not deleted, in the app or a library it references.
    private static bool HasTypes(INamespaceSymbol @namespace, HashSet<ISymbol> deleted) =>
        @namespace.GetTypeMembers().Any(type => !deleted.Contains(type))
        || @namespace.GetNamespaceMembers().Any(inner => HasTypes(inner, deleted));

    // The tree without nodes that each have lines of their own. A comment on the lines above a node stays, without the
    // node's indentation, which would be added to that of the next line.
    private static CompilationUnitSyntax WithoutLines(CompilationUnitSyntax root, List<SyntaxNode> nodes)
    {
        root = root.TrackNodes(nodes);
        foreach (var original in nodes)
        {
            var node = Current(root, original);
            var leading = node.GetLeadingTrivia();
            var keep = SyntaxRemoveOptions.KeepNoTrivia;
            if (
                leading.Any(trivia =>
                    !trivia.IsKind(SyntaxKind.WhitespaceTrivia) && !trivia.IsKind(SyntaxKind.EndOfLineTrivia)
                )
            )
            {
                int indentation = leading
                    .Reverse()
                    .TakeWhile(trivia => trivia.IsKind(SyntaxKind.WhitespaceTrivia))
                    .Count();
                root = root.ReplaceNode(node, node.WithLeadingTrivia(leading.Take(leading.Count - indentation)));
                node = Current(root, original);
                keep = SyntaxRemoveOptions.KeepLeadingTrivia;
            }
            root = root.RemoveNode(node, keep) ?? throw new InvalidOperationException("A line could not be removed.");
        }
        return root;
    }

    private static SyntaxNode Current(CompilationUnitSyntax root, SyntaxNode original) =>
        root.GetCurrentNode(original) ?? throw new InvalidOperationException("A line was lost.");

    private static bool IsFormatter(INamedTypeSymbol type) =>
        type.ToDisplayString() == Formatter && AppLibrary.Declares(type);

    private static Finding Removed(Removal removal)
    {
        var name = removal.Type.Name;
        var registrations = removal
            .Registrations.Select(line => new Evidence(line.File.Path, Number(line.Node), name))
            .ToList();
        var message =
            registrations.Count == 0
                ? $"Deleted {removal.File.Path}: {name} was never registered, so it never ran."
                : $"Deleted {removal.File.Path}: {name} returned the layout settings unchanged. Also removed its "
                    + $"registration in {string.Join(", ", registrations.Select(at => $"{at.Path}:{at.Line}"))}.";
        return Finding.Changed(
            "csharp.rewrite.removeUnusedFormatter",
            message,
            [new Evidence(removal.File.Path, 0, name), .. registrations]
        );
    }

    private static int Number(SyntaxNode node) => node.GetLocation().GetLineSpan().StartLinePosition.Line + 1;
}
