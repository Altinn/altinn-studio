using System.Text.RegularExpressions;
using Altinn.Studio.Cli.Upgrade.v8Tov9.CSharpApiMigration;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Altinn.Studio.Cli.Upgrade.v8Tov9;

internal sealed class UsingNamespaceMigration(CSharpSourceScanner scanner, MigrationResultBuilder builder)
{
    public bool Migrate(string oldNamespace, string newNamespace, Regex pathMatcher)
    {
        var csharpFiles = scanner.Files.Where(file => pathMatcher.IsMatch(file.RelativePath)).ToArray();
        if (csharpFiles.Length == 0)
        {
            builder.Findings.Add(
                UpgradeFinding.Skip("csharp.rewrite.noMatchingSources", $"No C# files matched {pathMatcher}")
            );
            return false;
        }

        var migrated = false;
        var matched = false;
        foreach (var csharpFile in csharpFiles)
        {
            var outcome = MigrateFile(csharpFile, oldNamespace, newNamespace);
            if (outcome == FileRewriteOutcome.NotFound)
                continue;
            matched = true;
            if (outcome == FileRewriteOutcome.Updated)
            {
                migrated = true;
                builder.Findings.Add(
                    UpgradeFinding.Changed(
                        "csharp.rewrite.moveNamespace",
                        $"Namespace migrated in {csharpFile.Path}: {oldNamespace} -> {newNamespace}",
                        [UpgradeEvidence.InApp(csharpFile.RelativePath, 0, oldNamespace)]
                    )
                );
            }
        }

        if (!matched)
        {
            builder.Findings.Add(
                UpgradeFinding.Skip(
                    "csharp.rewrite.namespaceAbsent",
                    $"Old namespace '{oldNamespace}' not found in matching files"
                )
            );
            return false;
        }

        return migrated;
    }

    private enum FileRewriteOutcome
    {
        NotFound,
        Updated,
        SkippedEncoding,
    }

    private FileRewriteOutcome MigrateFile(ScannedCSharpFile csharpFile, string oldNamespace, string newNamespace)
    {
        var root = csharpFile.Root;
        var oldUsings = root.DescendantNodes().OfType<UsingDirectiveSyntax>().Where(IsOldUsing).ToArray();
        if (oldUsings.Length == 0)
        {
            return FileRewriteOutcome.NotFound;
        }

        var scopesWithNewUsing = root.DescendantNodes()
            .OfType<UsingDirectiveSyntax>()
            .Where(IsNewUsing)
            .SelectMany(static usingDirective =>
                usingDirective.Parent is { } scope
                    ? [(scope, IsGlobal(usingDirective))]
                    : Array.Empty<(SyntaxNode, bool)>()
            )
            .ToHashSet();
        var updatedRoot = UpdateUsings(root, oldUsings, newNamespace, scopesWithNewUsing);

        return scanner.Update(csharpFile, updatedRoot) == csharpFile
            ? FileRewriteOutcome.SkippedEncoding
            : FileRewriteOutcome.Updated;

        bool IsOldUsing(UsingDirectiveSyntax usingDirective) =>
            usingDirective.Alias is null && usingDirective.Name?.ToString() == oldNamespace;

        bool IsNewUsing(UsingDirectiveSyntax usingDirective) =>
            usingDirective.Alias is null && usingDirective.Name?.ToString() == newNamespace;
    }

    private static CompilationUnitSyntax UpdateUsings(
        CompilationUnitSyntax root,
        UsingDirectiveSyntax[] oldUsings,
        string newNamespace,
        HashSet<(SyntaxNode Scope, bool Global)> scopesWithNewUsing
    )
    {
        var trackedRoot = root.TrackNodes(oldUsings);
        // A global using reaches every file, so only a global using of the new namespace makes it redundant.
        foreach (
            var oldUsingsInScope in oldUsings.GroupBy(static usingDirective =>
                (usingDirective.Parent, Global: IsGlobal(usingDirective))
            )
        )
        {
            var oldUsingsToRemove = oldUsingsInScope.AsEnumerable();
            var (scope, global) = oldUsingsInScope.Key;
            if (
                scope is not null
                && !scopesWithNewUsing.Contains((scope, true))
                && (global || !scopesWithNewUsing.Contains((scope, false)))
            )
            {
                var firstOldUsing = trackedRoot.GetCurrentNode(oldUsingsInScope.First());
                if (firstOldUsing is null)
                {
                    throw new InvalidOperationException("Failed to update using directive");
                }

                trackedRoot = ReplaceUsing(trackedRoot, firstOldUsing, newNamespace);
                oldUsingsToRemove = oldUsingsInScope.Skip(1);
            }

            foreach (var oldUsing in oldUsingsToRemove)
            {
                var currentOldUsing = trackedRoot.GetCurrentNode(oldUsing);
                if (currentOldUsing is not null)
                {
                    trackedRoot =
                        trackedRoot.RemoveNode(currentOldUsing, SyntaxRemoveOptions.KeepNoTrivia)
                        ?? throw new InvalidOperationException("Failed to remove using directive");
                }
            }
        }

        return trackedRoot;
    }

    private static bool IsGlobal(UsingDirectiveSyntax usingDirective) =>
        usingDirective.GlobalKeyword.IsKind(SyntaxKind.GlobalKeyword);

    private static CompilationUnitSyntax ReplaceUsing(
        CompilationUnitSyntax root,
        UsingDirectiveSyntax oldUsing,
        string newNamespace
    )
    {
        var oldName = oldUsing.Name;
        if (oldName is null)
        {
            throw new InvalidOperationException("Using directive has no namespace");
        }

        return root.ReplaceNode(
            oldUsing,
            oldUsing.WithName(SyntaxFactory.ParseName(newNamespace).WithTriviaFrom(oldName))
        );
    }
}
