using Altinn.Studio.Common.Domain.App;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Altinn.Studio.Cli.UpgradeV2.V8ToV9;

/// <summary>
/// Removes the <c>using</c> directives that import a namespace the project imports in every file, through implicit
/// usings or a <c>Using</c> item. The compiler only hints at such a directive, so this tidies the code the upgrade
/// leaves: a directive goes only when it is sure to import that namespace, and the comments and lines around it stay.
/// </summary>
internal sealed class RedundantUsings : IMigration
{
    private static readonly SyntaxAnnotation _redundant = new();

    // Altinn Studio generates the data model classes with their using directives, and the conversion of calculations
    // compares the code it generates with what is there when it runs again.
    private static readonly FilePattern _generated = new(AppPaths.Models + "/**/*.cs");
    private static readonly FilePattern _converted = new(AppPaths.App + "/logic/ConvertedLegacyRules/**/*.cs");

    public string Id => "csharp.removeRedundantUsingDirectives";
    public string Name => "Redundant using directives";
    public string CleanMessage => "No using directive repeats one the project imports in every file";

    public void Define(MigrationBuilder migration)
    {
        var project = migration.Reads(FormsAppFiles.Project);
        var code = migration.Edits(FormsAppFiles.Code);
        migration.Runs(run =>
        {
            if (run.Read(project) is not { } projectFile)
                return;

            var global = ProjectGlobalUsings.Of(ProjectFile.Read(projectFile.Document));
            if (global.Count == 0)
                return;

            foreach (var file in run.Open(code))
            {
                if (_generated.Matches(file.Path, ignoreCase: true) || _converted.Matches(file.Path, ignoreCase: true))
                    continue;

                var redundant = file
                    .Root.DescendantNodes()
                    .OfType<UsingDirectiveSyntax>()
                    .Where(directive => Imports(directive, file.Semantics, global))
                    .ToList();
                if (redundant.Count == 0)
                    continue;

                file.Replace(Remove(file.Root, redundant));
                run.Report(
                    Finding.Changed(
                        "v9.csharp.redundantUsings",
                        $"Removed {redundant.Count} redundant using directive(s) in {file.Path}.",
                        [new Evidence(file.Path)]
                    )
                );
            }
        });
    }

    // Whether a directive imports one of the namespaces. A directive outside a namespace declaration imports the
    // namespace it names. Inside one, the name can be of a namespace in it, which only the compiler can tell.
    private static bool Imports(UsingDirectiveSyntax directive, SemanticModel? semantics, IReadOnlySet<string> global)
    {
        if (
            directive.Alias is not null
            || directive.StaticKeyword.IsKind(SyntaxKind.StaticKeyword)
            || directive.Name is not { } name
            || !global.Contains(Written(name))
        )
            return false;

        return directive.Parent is CompilationUnitSyntax
            || semantics?.GetSymbolInfo(name).Symbol is INamespaceSymbol imported
                && imported.ToDisplayString() == Written(name);
    }

    // The name without spaces, and without global:: in front, which names the same namespace.
    private static string Written(NameSyntax name)
    {
        var written = string.Concat(name.WithoutTrivia().ToString().Where(c => !char.IsWhiteSpace(c)));
        return written.StartsWith("global::", StringComparison.Ordinal) ? written["global::".Length..] : written;
    }

    // A directive goes with its line. A comment or a preprocessor directive on the lines above it stays, and so does a
    // comment after it on its line, without the spaces before it.
    private static CompilationUnitSyntax Remove(CompilationUnitSyntax root, List<UsingDirectiveSyntax> directives)
    {
        var marked = root.ReplaceNodes(
            directives,
            (directive, _) =>
                directive
                    .WithLeadingTrivia(
                        directive.GetLeadingTrivia().All(IsBlank) ? default : directive.GetLeadingTrivia()
                    )
                    .WithTrailingTrivia(
                        directive.GetTrailingTrivia().Any(trivia => trivia.IsKind(SyntaxKind.SingleLineCommentTrivia))
                            ? directive.GetTrailingTrivia().Where(trivia => !trivia.IsKind(SyntaxKind.WhitespaceTrivia))
                            : default
                    )
                    .WithAdditionalAnnotations(_redundant)
        );
        var removed =
            marked.RemoveNodes(marked.GetAnnotatedNodes(_redundant), SyntaxRemoveOptions.KeepExteriorTrivia)
            ?? throw new InvalidOperationException("A compilation unit stays when its using directives go.");
        return WithoutBlankLinesAtTheTop(removed);
    }

    // The blank line after the directives that were first would otherwise be the first line of the file.
    private static CompilationUnitSyntax WithoutBlankLinesAtTheTop(CompilationUnitSyntax root)
    {
        var first = root.GetFirstToken(includeZeroWidth: true);
        var blank = first.LeadingTrivia.TakeWhile(IsBlank).ToList();
        var lastLine = blank.FindLastIndex(trivia => trivia.IsKind(SyntaxKind.EndOfLineTrivia));
        return lastLine < 0
            ? root
            : root.ReplaceToken(first, first.WithLeadingTrivia(first.LeadingTrivia.Skip(lastLine + 1)));
    }

    private static bool IsBlank(SyntaxTrivia trivia) =>
        trivia.IsKind(SyntaxKind.WhitespaceTrivia) || trivia.IsKind(SyntaxKind.EndOfLineTrivia);
}
