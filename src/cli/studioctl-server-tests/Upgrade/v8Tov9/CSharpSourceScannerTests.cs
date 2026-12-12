using Altinn.Studio.Cli.Upgrade.v8Tov9.CSharpApiMigration;
using Microsoft.CodeAnalysis;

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
}
