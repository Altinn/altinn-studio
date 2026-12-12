using Altinn.Studio.StudioctlServer.Upgrades.Migrations.v8Tov9;
using Altinn.Studio.StudioctlServer.Upgrades.Migrations.v8Tov9.CSharpApiMigration;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Altinn.Studio.StudioctlServer.Upgrades.Tests.v8Tov9;

public sealed class CSharpSourceScannerTests
{
    [Fact]
    public void Remove_InvalidatesReferencesInUnchangedCallers()
    {
        using var app = new TempAppFolder();
        app.Write("Base.cs", "public class Base { }");
        app.Write("Derived.cs", "public class Derived : Base { }");
        var scanner = SemanticScannerFactory.CreateScanner(Path.Combine(app.Root, "App"));
        var derived = scanner.Files.Single(f => f.RelativePath == "Derived.cs");
        Assert.NotNull(derived.SemanticModel?.Compilation.GetTypeByMetadataName("Base"));

        scanner.Remove(scanner.Files.Single(f => f.RelativePath == "Base.cs"));

        Assert.NotNull(derived.SemanticModel);
        Assert.Null(derived.SemanticModel.Compilation.GetTypeByMetadataName("Base"));
    }

    [Fact]
    public void SyntaxScan_ParsesCSharp15Unions()
    {
        // Without a compilation, files are parsed with the default language version of the Roslyn the
        // server ships. An app already on v9 gets C# 15 from net11.0 and may use unions when the upgrade
        // runs on it again. An older default turns the declaration into error nodes for every rewriter.
        using var app = new TempAppFolder();
        app.Write("Pet.cs", "public record Cat; public record Dog; public union Pet(Cat, Dog);");

        var file = Assert.Single(new CSharpSourceScanner(app.Root).Files);

        Assert.DoesNotContain(
            file.Root.GetDiagnostics(),
            static diagnostic => diagnostic.Severity == DiagnosticSeverity.Error
        );
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AStaleSyntaxTreeCannotReplaceOrRemoveANewerRevision(bool remove)
    {
        using var app = new TempAppFolder();
        var path = app.Write("Model.cs", "using System; class Model {}");
        var scanner = new CSharpSourceScanner(Path.Join(app.Root, "App"));
        var original = Assert.Single(scanner.Files);
        File.WriteAllText(path, "class Changed {}");

        if (remove)
            Assert.Throws<IOException>(() => scanner.Remove(original));
        else
            Assert.Throws<IOException>(() => scanner.Update(original, original.Root.WithUsings(default)));

        Assert.Equal("class Changed {}", app.Read("Model.cs"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void RewritesMatchTheExistingUtf8OutputAndLocateEvidenceInTheInput(bool semantic)
    {
        using var app = new TempAppFolder();
        var file = app.Write("Review.cs", "");
        File.WriteAllText(
            file,
            "using System;\nusing System.Linq;\n\n// Keep this line\nclass Review : IProcessTaskEnd { }\ninterface IProcessTaskEnd { }",
            new System.Text.UTF8Encoding(true)
        );
        var appFolder = Path.Combine(app.Root, "App");
        var scanner = semantic ? SemanticScannerFactory.CreateScanner(appFolder) : new CSharpSourceScanner(appFolder);
        var original = Assert.Single(scanner.Files);
        var first = scanner.Update(original, original.Root.WithUsings(original.Root.Usings.RemoveAt(0)));
        var second = scanner.Update(first, first.Root.WithUsings(default));
        var declaration = Assert.Single(second.Root.DescendantNodes().OfType<ClassDeclarationSyntax>());
        Assert.Equal(5, second.GetOriginalLine(declaration));
        Assert.Equal(3, second.GetLine(declaration));
        var result = new RemovedTaskEventInterfaceDetector(scanner).Detect();
        var location = Assert.Single(result.Messages, message => message.Status == UpgradeMessageStatus.Warning);
        Assert.StartsWith("Review.cs:3:", location.Text, StringComparison.Ordinal);
        var finding = Assert.Single(result.Findings);
        Assert.All(finding.Evidence, evidence => Assert.Equal(5, evidence.Line));
        Assert.False(File.ReadAllBytes(file).AsSpan().StartsWith(System.Text.Encoding.UTF8.Preamble));
    }

    [Fact]
    public async Task UnreadableSourceIsLeftForManualReviewWhileSafeEditsProceed()
    {
        using var app = new TempAppFolder();
        var project = app.Write("App.csproj", "<Project/>");
        var file = app.WriteBytes("Review.cs", [.. "using System;\n// "u8, 0xff, .. "\nclass Handler { }"u8]);
        var before = app.ReadBytes("Review.cs");
        app.Write("Program.cs", "using Microsoft.OpenApi.Models;\nclass Program { }");
        var source = new CSharpMigrations(project, null);
        var report = new UpgradeReport();
        var pipeline = new MigrationPipeline(app.Root, null, report, TestContext.Current.CancellationToken);
        await pipeline.Run(source.BeforeRestore());
        Assert.Equal(MigrationStatus.Manual, pipeline.Status);
        Assert.Equal("App/Review.cs", Assert.Single(Assert.Single(report.Findings).Evidence).Path);
        Assert.Equal(before, await File.ReadAllBytesAsync(file, TestContext.Current.CancellationToken));
        Assert.Contains("using Microsoft.OpenApi;", app.Read("Program.cs"));
    }
}
