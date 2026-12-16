using Altinn.Studio.Cli.UpgradeV2.Forms;
using Altinn.Studio.Common.Domain.App;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Altinn.Studio.Cli.UpgradeV2.V7ToV8;

internal static class V7Code
{
    public static readonly CSharpFiles Files = new(FormsProject.Pattern, V7Project.Value);
    public static readonly CSharpFiles Program = Files.Only(AppPaths.Program);

    public static Evidence At(CSharpFile file, SyntaxNode node) =>
        new(file.Path, node.GetLocation().GetLineSpan().StartLinePosition.Line + 1, node.ToString());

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
