using Altinn.Studio.Cli.Upgrade.Forms;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Altinn.Studio.Cli.Upgrade.V8ToV9;

/// <summary>
/// Points the <c>using</c> directives of the app's code at the namespaces that types have in v9. Only directives are
/// changed: a type written with its namespace in front is left for the compiler to report.
/// </summary>
/// <param name="id">Names the migration, since an upgrade has one for each group of namespaces that moved.</param>
/// <param name="name">What a person sees it as.</param>
/// <param name="files">The C# files the namespaces are used in.</param>
/// <param name="moved">From the namespace in v8 to the namespace in v9.</param>
internal sealed class MovedNamespaces(string id, string name, CSharpFiles files, params (string V8, string V9)[] moved)
    : IMigration
{
    public string Id => id;
    public string Name => name;
    public string CleanMessage => "No using directive for a namespace that moved";

    public void Define(MigrationBuilder migration)
    {
        var code = migration.Edits(files);
        migration.Runs(run =>
        {
            foreach (var file in run.Open(code))
            {
                foreach (var (v8, v9) in moved)
                {
                    if (!CSharpFileIndex.Of(file.Root).HasNamespaceTokens(v8))
                        continue;
                    var before = Usings(file.Root, v8);
                    if (before.Count == 0)
                        continue;

                    file.Replace(Move(file.Root, before, v9));
                    run.Report(
                        Finding.Changed(
                            "csharp.rewrite.moveNamespace",
                            $"Replaced using {v8} with using {v9} in {file.Path}.",
                            [CSharpFile.At(file.Path, before[0], v8)]
                        )
                    );
                }
            }
        });
    }

    private static bool IsGlobal(UsingDirectiveSyntax directive) =>
        directive.GlobalKeyword.IsKind(SyntaxKind.GlobalKeyword);

    private static List<UsingDirectiveSyntax> Usings(SyntaxNode scope, string @namespace) =>
        [
            .. scope
                .DescendantNodes()
                .OfType<UsingDirectiveSyntax>()
                .Where(directive =>
                    directive.Alias is null
                    && directive.StaticKeyword.IsKind(SyntaxKind.None)
                    && directive.Name?.ToString() == @namespace
                ),
        ];

    // In each compilation unit or namespace, the first directive for the old namespace becomes one for the new, unless
    // there is one already, and the rest are removed. A global directive also applies in the app's other files, so only
    // another global one takes its place.
    private static CompilationUnitSyntax Move(CompilationUnitSyntax root, List<UsingDirectiveSyntax> before, string v9)
    {
        var renamed = before
            .GroupBy(directive => directive.Parent)
            .Select(scope => (Scope: scope.Key, First: scope.FirstOrDefault(IsGlobal) ?? scope.First()))
            .Where(move =>
                move.Scope is { } scope
                && !Usings(scope, v9).Any(to => to.Parent == scope && (IsGlobal(to) || !IsGlobal(move.First)))
            )
            .Select(move => move.First)
            .ToHashSet();
        var tracked = root.TrackNodes(before);
        foreach (var directive in before)
        {
            var current =
                tracked.GetCurrentNode(directive) ?? throw new InvalidOperationException("A using directive was lost.");
            tracked =
                renamed.Contains(directive) && current.Name is { } written
                    ? tracked.ReplaceNode(
                        current,
                        current.WithName(SyntaxFactory.ParseName(v9).WithTriviaFrom(written))
                    )
                    : tracked.RemoveNode(current, SyntaxRemoveOptions.KeepNoTrivia)
                        ?? throw new InvalidOperationException("The file has nothing left.");
        }
        return tracked;
    }
}
