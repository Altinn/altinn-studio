using Altinn.Studio.Cli.Upgrade;
using Altinn.Studio.Cli.Upgrade.v8Tov9.CSharpApiMigration;
using Altinn.Studio.Common.Domain.App;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Studioctl.Tests.Upgrade.v8Tov9;

public sealed class SourceFilePathsTests
{
    [Fact]
    public void NormalizedExactMatches_KeepDistinctCasing_AndIgnoreCandidateOrder()
    {
        using var app = new TempAppFolder();
        var upper = AppPath.Parse("Source.cs");
        var lower = AppPath.Parse("source.cs");
        var lowerOs = Path.Combine(app.Root, "source.cs");
        var normalizedUpper = Path.Combine(app.Root, "nested", "..", "Source.cs");

        string?[] candidates = [null, "", lowerOs, normalizedUpper];
        var matches = app.App.MatchExternalPaths([upper, lower], candidates, static path => path);

        Assert.Equal(2, matches.Count);
        Assert.Equal(normalizedUpper, matches[upper]);
        Assert.Equal(lowerOs, matches[lower]);
    }

    [Fact]
    public void AmbiguousExactSourceOrTargetPaths_AreNotPaired()
    {
        using var app = new TempAppFolder();
        var path = AppPath.Parse("Source.cs");
        var osPath = Path.Combine(app.Root, "Source.cs");
        var equivalent = Path.Combine(app.Root, "nested", "..", "Source.cs");

        Assert.Empty(app.App.MatchExternalPaths([path, path], [osPath], static candidate => candidate));
        Assert.Empty(app.App.MatchExternalPaths([path], [osPath, equivalent], static candidate => candidate));
    }

    [Fact]
    public void AmbiguousFoldedSourceOrTargetPaths_DoNotStealAnExactMatch()
    {
        using var app = new TempAppFolder();
        var titlePath = AppPath.Parse("App/Source.cs");
        var lowerPath = AppPath.Parse("App/source.cs");
        var upperPath = AppPath.Parse("App/SOURCE.cs");
        var title = app.Write("Source.cs", "class Source { }");
        var lower = Path.Combine(app.Root, "App", "source.cs");
        var upper = Path.Combine(app.Root, "App", "SOURCE.cs");
        var caseInsensitive = UpgradeApp.Open(app.Root, caseInsensitive: true);

        Assert.Empty(
            caseInsensitive.MatchExternalPaths([titlePath, lowerPath], [upper], static candidate => candidate)
        );
        Assert.Empty(caseInsensitive.MatchExternalPaths([upperPath], [title, lower], static candidate => candidate));
        var matches = caseInsensitive.MatchExternalPaths(
            [titlePath, lowerPath],
            [title],
            static candidate => candidate
        );
        Assert.Equal(titlePath, Assert.Single(matches).Key);
        Assert.Equal(title, matches[titlePath]);
    }

    [Fact]
    public void CaseInsensitiveFlag_ControlsFoldedLookup_AndNeverPairsMissingFiles()
    {
        using var app = new TempAppFolder();
        var sourcePath = AppPath.Parse("App/Source.cs");
        app.Write("Source.cs", "class Source { }");
        var varied = Path.Combine(app.Root, "App", "SOURCE.cs");

        Assert.Empty(
            UpgradeApp
                .Open(app.Root, caseInsensitive: false)
                .MatchExternalPaths([sourcePath], [varied], static candidate => candidate)
        );

        var simulated = UpgradeApp
            .Open(app.Root, caseInsensitive: true)
            .MatchExternalPaths([sourcePath], [varied], static candidate => candidate);
        Assert.Equal(varied, Assert.Single(simulated).Value);

        var missing = Path.Combine(app.Root, "App", "Missing.cs");
        Assert.Empty(
            UpgradeApp
                .Open(app.Root, caseInsensitive: true)
                .MatchExternalPaths([AppPath.Parse("App/missing.cs")], [missing], static candidate => candidate)
        );
    }

    [Fact]
    public void UniqueExistingCaseVariation_PairsTheScannerWithItsCompiledTree()
    {
        using var app = new TempAppFolder();
        const string source = "class Source { }";
        app.Write("Source.cs", source);
        var varied = Path.Combine(app.Root, "App", "SOURCE.cs");
        if (!File.Exists(varied))
        {
            Assert.Skip("This filesystem does not support case-insensitive file lookup.");
        }

        var tree = CSharpSyntaxTree.ParseText(
            source,
            path: varied,
            cancellationToken: TestContext.Current.CancellationToken
        );
        var scanner = new CSharpSourceScanner(
            UpgradeApp.Open(Path.Combine(app.Root, "App")),
            CSharpCompilation.Create("App", [tree])
        );

        var model = Assert.IsAssignableFrom<SemanticModel>(Assert.Single(scanner.Files).SemanticModel);
        Assert.Same(tree, model.SyntaxTree);
    }

    [Fact]
    public void DistinctExistingCaseSensitiveFiles_RetainTheirOwnSemanticModels()
    {
        using var app = new TempAppFolder();
        var upper = app.Write("Source.cs", "class Upper { }");
        var lower = Path.Combine(app.Root, "App", "source.cs");
        if (File.Exists(lower))
        {
            Assert.Skip("This filesystem cannot hold two files differing only in case.");
        }
        app.Write("source.cs", "class Lower { }");
        var upperPath = AppPath.Parse("App/Source.cs");
        var lowerPath = AppPath.Parse("App/source.cs");
        var upperTree = CSharpSyntaxTree.ParseText(
            "class Upper { }",
            path: upper,
            cancellationToken: TestContext.Current.CancellationToken
        );
        var lowerTree = CSharpSyntaxTree.ParseText(
            "class Lower { }",
            path: lower,
            cancellationToken: TestContext.Current.CancellationToken
        );
        var scanner = new CSharpSourceScanner(app.App, CSharpCompilation.Create("App", [upperTree, lowerTree]));

        Assert.Same(
            upperTree,
            Assert
                .IsAssignableFrom<SemanticModel>(scanner.Files.Single(file => file.Path == upperPath).SemanticModel)
                .SyntaxTree
        );
        Assert.Same(
            lowerTree,
            Assert
                .IsAssignableFrom<SemanticModel>(scanner.Files.Single(file => file.Path == lowerPath).SemanticModel)
                .SyntaxTree
        );
        // Uniqueness in the two input lists is insufficient when the filesystem contains both paths,
        // even when case-insensitive matching is enabled.
        Assert.Empty(app.App.MatchExternalPaths([upperPath], [lower], static candidate => candidate));
        Assert.Empty(
            UpgradeApp
                .Open(app.Root, caseInsensitive: true)
                .MatchExternalPaths([upperPath], [lower], static candidate => candidate)
        );
    }
}
