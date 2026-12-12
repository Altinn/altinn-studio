using Altinn.Studio.Cli.Upgrade;
using Altinn.Studio.Cli.Upgrade.v8Tov9;
using Altinn.Studio.Cli.Upgrade.v8Tov9.CSharpApiMigration;
using Altinn.Studio.StudioctlServer.Studioctl;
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
    public void AStaleSyntaxTreeCannotReplaceOrRemoveANewerRevision(bool remove)
    {
        using var app = new TempAppFolder();
        var path = app.Write("Model.cs", "using System; class Model {}");
        var scanner = app.Scan();
        var original = Assert.Single(scanner.Files);
        File.WriteAllText(path, "class Changed {}");

        if (remove)
            scanner.Remove(original);
        else
            scanner.Update(original, original.Root.WithUsings(default));

        var edit = Assert.Single(scanner.Complete().Edits);
        Assert.Equal(original.Content, edit.Expected);
        Assert.Equal(remove, edit.Proposed is null);
        Assert.Throws<IOException>(() => FileInstallation.ApplyAll([edit]));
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
        Assert.Equal(new CSharpLocation("Review.cs", 3, 5), second.At(declaration));
        var result = new RemovedTaskEventInterfaceDetector(scanner).Detect();
        var location = Assert.Single(result.Messages, message => message.Status == UpgradeMessageStatus.Warning);
        Assert.StartsWith("Review.cs:3:", location.Text, StringComparison.Ordinal);
        var finding = Assert.Single(result.Findings);
        var match = Assert.Single(Assert.IsType<RemovedApiSites>(finding.Detail).Matches);
        Assert.Equal("IProcessTaskEnd", match.BaseType);
        Assert.Equal(3, match.Line);
        Assert.Equal(5, Assert.Single(finding.Evidence).Line);
        var edit = Assert.Single(scanner.Complete().Edits);
        Assert.Empty(scanner.Complete().Edits);
        Assert.Equal(original.Content, File.ReadAllBytes(file));
        Assert.Equal(original.Content, edit.Expected);
        Assert.Equal(second.Content, edit.Proposed);
        FileInstallation.ApplyAll([edit]);
        Assert.Equal(second.Content, File.ReadAllBytes(file));
        Assert.False(File.ReadAllBytes(file).AsSpan().StartsWith(System.Text.Encoding.UTF8.Preamble));
    }

    [Fact]
    public void CompletingARuleCombinesItsEditsAndStartsTheNextRuleAtTheAcceptedRevision()
    {
        using var app = new TempAppFolder();
        var path = app.Write("Model.cs", "using System; class Model {}");
        var scanner = app.Scan();
        var original = Assert.Single(scanner.Files);
        var changed = scanner.Update(original, original.Root.WithUsings(default));
        var companion = new DocumentEdit(Path.Combine(app.Root, "model.json"), null, "{}"u8.ToArray());

        var proposal = scanner.Complete(new MigrationResult(edits: [companion]));

        Assert.Equal([companion.Path, path], proposal.Edits.Select(edit => edit.Path));
        Assert.False(File.Exists(companion.Path));
        Assert.Equal(original.Content, File.ReadAllBytes(path));
        TempAppFolder.Apply(proposal);
        Assert.Equal(changed.Content, File.ReadAllBytes(path));
        Assert.Empty(scanner.Complete().Edits);

        scanner.Remove(changed);
        var removal = Assert.Single(scanner.Complete().Edits);
        Assert.Equal(changed.Content, removal.Expected);
        Assert.Null(removal.Proposed);
        FileInstallation.ApplyAll([removal]);
        Assert.False(File.Exists(path));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AsciiRewritesKeepTheOriginalBytesAroundTheEdit(bool semantic)
    {
        using var app = new TempAppFolder();
        const string code = "// Før\nclass Model { string Example() => \"ø\"; } // Etter å\n";
        var encoding = System.Text.Encoding.Latin1;
        var path = app.WriteBytes("Model.cs", encoding.GetBytes(code));
        var dir = Path.Join(app.Root, "App");
        var scanner = semantic ? SemanticScannerFactory.CreateScanner(dir) : new CSharpSourceScanner(dir);
        var file = Assert.Single(scanner.Files);
        var method = Assert.Single(file.Root.DescendantNodes().OfType<MethodDeclarationSyntax>());
        var root = file.Root.ReplaceToken(
            method.Identifier,
            Microsoft.CodeAnalysis.CSharp.SyntaxFactory.Identifier("ReadAsync")
        );
        var updated = scanner.Update(file, root);
        FileInstallation.ApplyAll(scanner.Complete().Edits);

        Assert.Equal(
            encoding.GetBytes(code.Replace("Example", "ReadAsync", StringComparison.Ordinal)),
            File.ReadAllBytes(path)
        );
        Assert.Equal(semantic, updated.SemanticModel is not null);
        Assert.Empty(scanner.UnsupportedEncoding);
        Assert.Empty(new CSharpSourceScanner(dir).UnsupportedEncoding);
    }

    [Fact]
    public void AnEditCannotRewriteAnOpaqueByteAsAReplacementCharacter()
    {
        using var app = new TempAppFolder();
        var bytes = System.Text.Encoding.Latin1.GetBytes("class Model { string Example() => \"ø\"; }");
        var path = app.WriteBytes("Model.cs", bytes);
        var scanner = app.Scan();
        var file = Assert.Single(scanner.Files);
        var type = Assert.Single(file.Root.Members.OfType<ClassDeclarationSyntax>());
        var proposal = file.Root.ReplaceNode(type, type.WithMembers(default));
        Assert.Throws<InvalidDataException>(() => scanner.Update(file, proposal));
        Assert.Throws<InvalidDataException>(() => scanner.Remove(file));
        Assert.Empty(scanner.Complete().Edits);
        Assert.Equal(bytes, File.ReadAllBytes(path));
    }

    [Fact]
    public async Task UnreadableSourceIsLeftForManualReviewWhileSafeEditsProceed()
    {
        using var app = new TempAppFolder();
        var project = app.Write("App.csproj", "<Project/>");
        var file = app.WriteBytes("Review.cs", [.. "using System;\n// "u8, 0xff, 0x00, .. "\nclass Handler { }"u8]);
        var before = app.ReadBytes("Review.cs");
        app.Write("Program.cs", "using Microsoft.OpenApi.Models;\nclass Program { }");
        var source = new CSharpMigrations(project, null);
        var report = new UpgradeReport();
        var pipeline = app.Pipeline(report, TestContext.Current.CancellationToken);
        await pipeline.Run(source.BeforeRestore());
        Assert.Equal(MigrationStatus.Manual, pipeline.Status);
        var manual = Assert.Single(report.Findings, finding => finding.RequiresManualWork);
        Assert.Equal("v9.csharp.encoding", manual.Code);
        Assert.Equal("App/Review.cs", Assert.Single(manual.Evidence).Path);
        var changed = Assert.Single(report.Findings, finding => finding.RuleId == "csharp.openApiNamespace");
        Assert.Equal(new NamespaceMove("Microsoft.OpenApi.Models", "Microsoft.OpenApi"), changed.Detail);
        Assert.Equal("App/Program.cs", Assert.Single(changed.Evidence).Path);
        var encoding = Assert.Single(report.RenderedSteps, step => step.RuleId == "csharp.encoding");
        Assert.EndsWith("Files: Review.cs", Assert.Single(encoding.Messages).Text, StringComparison.Ordinal);
        Assert.Equal(before, await File.ReadAllBytesAsync(file, TestContext.Current.CancellationToken));
        Assert.Contains("using Microsoft.OpenApi;", app.Read("Program.cs"));
    }
}
