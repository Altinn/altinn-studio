using Altinn.Studio.Cli.Upgrade.Forms;
using Altinn.Studio.Common.Domain.App;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Altinn.Studio.Cli.Upgrade.V7ToV8;

internal static class V7Code
{
    // v8 keeps most of Interface as obsolete types, but moves IProcessEngine out of it.
    public static readonly Derived<CSharpProject> Analysis = new FormsProject(
        "v7",
        "Altinn.App.Core.Interface.IProcessEngine"
    ).Analysis();

    public static readonly CSharpFiles Files = new(FormsProject.Pattern, V7Code.Analysis);
    public static readonly CSharpFiles Program = Files.Only(AppPaths.Program);

    public static Evidence At(CSharpFile file, SyntaxNode node) => CSharpFile.At(file.Path, node, node.ToString());

    public static SyntaxTrivia NewLine(SyntaxNode node) =>
        node.DescendantTrivia().FirstOrDefault(t => t.IsKind(SyntaxKind.EndOfLineTrivia))
            is { RawKind: (int)SyntaxKind.EndOfLineTrivia } line
            ? line
            : SyntaxFactory.LineFeed;

    public static CompilationUnitSyntax Import(CompilationUnitSyntax root, string ns) =>
        root.AddUsings(
            SyntaxFactory
                .UsingDirective(SyntaxFactory.ParseName(ns))
                .NormalizeWhitespace()
                .WithTrailingTrivia(NewLine(root))
        );
}
