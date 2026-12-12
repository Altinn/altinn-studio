using Altinn.Studio.Cli.Upgrade.v8Tov9.CSharpApiMigration;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Studioctl.Tests.Upgrade.v8Tov9;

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
    public void RewritesPreserveTheBomAndLocateEvidenceInTheInput(bool semantic)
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
        Assert.Equal(5, second.GetLine(declaration));
        var finding = Assert.Single(new RemovedTaskEventInterfaceDetector(scanner).Detect().Findings);
        Assert.All(finding.Evidence, evidence => Assert.Equal(5, evidence.Line));
        Assert.True(File.ReadAllBytes(file).AsSpan().StartsWith(System.Text.Encoding.UTF8.Preamble));
    }

    [Fact]
    public void ARewriteNeverPersistsReplacementCharactersFromInvalidUtf8()
    {
        using var app = new TempAppFolder();
        var file = app.Write("Review.cs", "");
        byte[] contents = [.. "using System;\n// "u8, 0xff, .. "\nclass Handler { }"u8];
        File.WriteAllBytes(file, contents);
        var scanner = new CSharpSourceScanner(Path.Combine(app.Root, "App"));
        var original = Assert.Single(scanner.Files);
        Assert.Throws<InvalidDataException>(() => scanner.Update(original, original.Root.WithUsings(default)));
        Assert.Equal(contents, File.ReadAllBytes(file));
    }
}
