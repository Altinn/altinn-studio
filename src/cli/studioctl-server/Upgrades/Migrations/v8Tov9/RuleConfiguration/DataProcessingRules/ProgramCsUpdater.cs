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
internal sealed class ProgramCsUpdater(string root)
{
    private readonly Lazy<Source?> _source = new(() => Read(root));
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

    internal (DocumentEdit Edit, ValueList<string> Classes)? PlanEdit()
    {
        if (_updated is null || _source.Value is not { } source)
            return null;
        var updated = AddNamespace(_updated).ToFullString();
        var edit = Utf8TextFile.RewriteCSharp(source.Path, source.Original, updated);
        return source.Original.AsSpan().SequenceEqual(edit.Proposed) ? null : (edit, [.. _registered]);
    }

    private sealed record Source(string Path, byte[] Original, CompilationUnitSyntax Root);

    private static Source? Read(string root)
    {
        if (UpgradeApp.Find(root, AppPaths.Program) is not { } path)
            return null;
        var input = File.ReadAllBytes(path);
        if (!System.Text.Unicode.Utf8.IsValid(input))
            return null;

        var (content, _) = Utf8TextFile.Decode(input);
        return new Source(path, input, CSharpSyntaxTree.ParseText(content).GetCompilationUnitRoot());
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
