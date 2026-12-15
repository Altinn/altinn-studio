using Altinn.Studio.Common.Domain;
using Altinn.Studio.Common.Domain.App;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Altinn.Studio.Cli.Upgrade.v8Tov9.RuleConfiguration.DataProcessingRules;

/// <summary>
/// One registration document for all layout sets in the calculation rule. Rewrites compose
/// in discovery order. The caller receives at most one edit against the original bytes.
/// </summary>
internal sealed class ProgramCsUpdater(UpgradeApp app)
{
    private readonly Lazy<Source?> _source = new(() => Read(app));
    private readonly List<string> _registered = [];
    private CompilationUnitSyntax? _updated;

    internal bool TryRegister(string className)
    {
        if (_source.Value is not { } source)
            return false;
        var rewriter = new ProgramCsRewriter(className);
        if (rewriter.Visit(_updated ?? source.Root) is not CompilationUnitSyntax next || !rewriter.RegistrationAdded)
            return false;
        _registered.Add(className);
        _updated = next;
        return true;
    }

    internal (WorkspaceEdit.WriteFile Edit, CompilationUnitSyntax Root, ValueList<string> Classes)? PlanEdit()
    {
        if (_updated is null || _source.Value is not { } source)
            return null;
        var updatedRoot = AddNamespace(_updated);
        var updated = updatedRoot.ToFullString();
        return source.Document.ReplaceVerbatim(updated) is { } edit ? (edit, updatedRoot, [.. _registered]) : null;
    }

    private sealed record Source(TextFile Document, CompilationUnitSyntax Root);

    private static Source? Read(UpgradeApp app)
    {
        if (app.Read(app.InApp("Program.cs")) is not { } file)
            return null;
        if (!file.TryAsText(out var doc))
            return null;

        return new Source(doc, CSharpSyntaxTree.ParseText(doc.Text).GetCompilationUnitRoot());
    }

    private static CompilationUnitSyntax AddNamespace(CompilationUnitSyntax root)
    {
        if (root.Usings.Any(directive => directive.Name?.ToString() == DataProcessorFile.GeneratedNamespace))
            return root;

        var directive = SyntaxFactory
            .UsingDirective(SyntaxFactory.ParseName(DataProcessorFile.GeneratedNamespace))
            .WithUsingKeyword(SyntaxFactory.Token(SyntaxKind.UsingKeyword).WithTrailingTrivia(SyntaxFactory.Space));
        if (root.Usings.Count == 0)
            return root.AddUsings(directive.WithTrailingTrivia(SyntaxFactory.LineFeed));

        var last = root.Usings[^1];
        return root.AddUsings(
            directive.WithLeadingTrivia(last.GetLeadingTrivia()).WithTrailingTrivia(last.GetTrailingTrivia())
        );
    }
}
