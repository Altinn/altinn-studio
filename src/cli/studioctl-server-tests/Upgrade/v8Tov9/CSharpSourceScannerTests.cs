using Altinn.Studio.Cli.Upgrade;
using Altinn.Studio.Cli.Upgrade.v8Tov9;
using Altinn.Studio.Cli.Upgrade.v8Tov9.CSharpApiMigration;
using Altinn.Studio.Common.Domain.App;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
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

        var file = Assert.Single(app.Scan().Files);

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
        if (remove)
        {
            var delete = Assert.IsType<WorkspaceEdit.DeleteFile>(edit);
            Assert.Equal(original.Content, delete.Expected);
        }
        else
        {
            var write = Assert.IsType<WorkspaceEdit.WriteFile>(edit);
            Assert.Equal(original.Content, write.Expected);
        }
        Assert.Throws<IOException>(() => UpgradeWorkspace.ApplyDirect(app.Root, [edit]));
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
        var scanner = semantic
            ? SemanticScannerFactory.CreateScanner(appFolder)
            : new CSharpSourceScanner(UpgradeApp.Open(appFolder));
        var original = Assert.Single(scanner.Files);
        var first = scanner.Update(original, original.Root.WithUsings(original.Root.Usings.RemoveAt(0)));
        var second = scanner.Update(first, first.Root.WithUsings(default));
        var declaration = Assert.Single(second.Root.DescendantNodes().OfType<ClassDeclarationSyntax>());
        Assert.Equal(new CSharpLocation("Review.cs", 3, 5), second.At(declaration));
        var result = new RemovedTaskEventInterfaceDetector(scanner).Detect();
        Assert.Equal(2, result.Findings.Count);
        var location = Assert.Single(result.Messages, message => message.Status == "WARN");
        Assert.Equal("Review.cs:3: Review : IProcessTaskEnd", location.Text);
        Assert.All(
            result.Findings,
            finding =>
                Assert.Equal(
                    UpgradeEvidence.File("App/Review.cs", 5, "Review : IProcessTaskEnd"),
                    Assert.Single(finding.Evidence)
                )
        );
        var edit = Assert.IsType<WorkspaceEdit.WriteFile>(Assert.Single(scanner.Complete().Edits));
        Assert.Empty(scanner.Complete().Edits);
        Assert.Equal(original.Content, File.ReadAllBytes(file));
        Assert.Equal(original.Content, edit.Expected);
        Assert.Equal(second.Content, edit.Proposed);
        UpgradeWorkspace.ApplyDirect(scanner.App.Root, [edit]);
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
        var companion = WorkspaceEdit.Create(AppPath.Parse("model.json"), "{}"u8.ToArray());

        var proposal = scanner.Complete(new MigrationResult(edits: [companion]));

        Assert.Equal([companion.Path, AppPath.Parse("App/Model.cs")], proposal.Edits.Select(edit => edit.Path));
        Assert.False(File.Exists(app.App.ResolveOsPath(companion.Path)));
        Assert.Equal(original.Content, File.ReadAllBytes(path));
        app.Apply(proposal);
        Assert.Equal(changed.Content, File.ReadAllBytes(path));
        Assert.Empty(scanner.Complete().Edits);

        scanner.Remove(changed);
        var removal = Assert.IsType<WorkspaceEdit.DeleteFile>(Assert.Single(scanner.Complete().Edits));
        Assert.Equal(changed.Content, removal.Expected);
        UpgradeWorkspace.ApplyDirect(app.Root, [removal]);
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
        var scanner = semantic
            ? SemanticScannerFactory.CreateScanner(dir)
            : new CSharpSourceScanner(UpgradeApp.Open(dir));
        var file = Assert.Single(scanner.Files);
        var method = Assert.Single(file.Root.DescendantNodes().OfType<MethodDeclarationSyntax>());
        var root = file.Root.ReplaceToken(
            method.Identifier,
            Microsoft.CodeAnalysis.CSharp.SyntaxFactory.Identifier("ReadAsync")
        );
        var updated = scanner.Update(file, root);
        UpgradeWorkspace.ApplyDirect(scanner.App.Root, scanner.Complete().Edits);

        Assert.Equal(
            encoding.GetBytes(code.Replace("Example", "ReadAsync", StringComparison.Ordinal)),
            File.ReadAllBytes(path)
        );
        Assert.Equal(semantic, updated.SemanticModel is not null);
        Assert.Empty(scanner.UnsupportedEncoding);
        Assert.Empty(new CSharpSourceScanner(UpgradeApp.Open(dir)).UnsupportedEncoding);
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
        Assert.Same(file, scanner.Update(file, proposal));
        Assert.Throws<InvalidDataException>(() => scanner.Remove(file));
        var completed = scanner.Complete();
        Assert.Empty(completed.Edits);
        var manual = Assert.Single(completed.Findings);
        Assert.Equal("v9.csharp.encoding", manual.Code);
        Assert.Equal("App/Model.cs", Assert.Single(manual.Evidence).Path.Value);
        Assert.Equal(bytes, File.ReadAllBytes(path));
    }

    [Fact]
    public void RedundantUsingWithNonAsciiCommentInLegacyEncoding_SkipsFileAndContinues()
    {
        using var app = new TempAppFolder();
        var legacyBytes = System.Text.Encoding.Latin1.GetBytes("using System.Linq; /* Før */\nclass Legacy { }\n");
        var legacyPath = app.WriteBytes("Legacy.cs", legacyBytes);
        var utf8Path = app.Write("Clean.cs", "using System.Linq;\nclass Clean { }\n");
        var scanner = app.Scan();

        var result = scanner.Complete(
            RedundantUsingDirectiveMigration.Run(scanner, new HashSet<string>(["System.Linq"]))
        );

        Assert.Equal(MigrationStatus.Manual, result.Status);
        var manual = Assert.Single(result.Findings, f => f.RequiresManualWork);
        Assert.Equal("v9.csharp.encoding", manual.Code);
        Assert.Equal("App/Legacy.cs", Assert.Single(manual.Evidence).Path.Value);
        app.Apply(result);
        Assert.Equal(legacyBytes, File.ReadAllBytes(legacyPath));
        Assert.DoesNotContain("System.Linq", File.ReadAllText(utf8Path), StringComparison.Ordinal);
    }

    [Fact]
    public async Task UnreadableSourceIsLeftForManualReviewWhileSafeEditsProceed()
    {
        using var app = new TempAppFolder();
        app.Write("App.csproj", "<Project/>");
        var file = app.WriteBytes("Review.cs", [.. "using System;\n// "u8, 0xff, 0x00, .. "\nclass Handler { }"u8]);
        var before = app.ReadBytes("Review.cs");
        app.Write("Program.cs", "using Microsoft.OpenApi.Models;\nclass Program { }");
        var source = new CSharpMigrations(app.App);
        var report = new UpgradeReport();
        var pipeline = app.Pipeline(report, TestContext.Current.CancellationToken);
        await pipeline.Run(source.BeforeRestore());
        Assert.Equal(MigrationStatus.Manual, pipeline.Status);
        var manual = Assert.Single(report.Findings, finding => finding.RequiresManualWork);
        Assert.Equal("v9.csharp.encoding", manual.Code);
        Assert.Equal("App/Review.cs", Assert.Single(manual.Evidence).Path.Value);
        var changed = Assert.Single(report.Findings, finding => finding.RuleId == "csharp.openApiNamespace");
        Assert.Equal("csharp.rewrite.moveNamespace", changed.Code);
        Assert.Equal(
            UpgradeEvidence.File("App/Program.cs", 0, "Microsoft.OpenApi.Models"),
            Assert.Single(changed.Evidence)
        );
        Assert.Equal(before, await File.ReadAllBytesAsync(file, TestContext.Current.CancellationToken));
        Assert.Contains("using Microsoft.OpenApi;", app.Read("Program.cs"));
    }

    [Fact]
    public void SyncExternalEdit_RefreshesCachedFileForLaterConsumers()
    {
        using var app = new TempAppFolder();
        var path = app.Write("Program.cs", "class Program { }");
        var scanner = SemanticScannerFactory.CreateScanner(Path.Combine(app.Root, "App"));
        Assert.Contains("class Program", Assert.Single(scanner.Files).Root.ToFullString());

        const string updatedSource = "class Program { public int Updated { get; } }";
        var updatedBytes = System.Text.Encoding.UTF8.GetBytes(updatedSource);
        var updatedRoot = CSharpSyntaxTree
            .ParseText(updatedSource, cancellationToken: TestContext.Current.CancellationToken)
            .GetCompilationUnitRoot(TestContext.Current.CancellationToken);
        File.WriteAllBytes(path, updatedBytes);
        scanner.SyncExternalEdit(AppPath.Parse("Program.cs"), updatedRoot, updatedBytes);

        var refreshed = Assert.Single(scanner.Files);
        Assert.Contains("Updated", refreshed.Root.ToFullString(), StringComparison.Ordinal);
        Assert.NotNull(
            refreshed
                .SemanticModel?.Compilation.GetTypeByMetadataName("Program")
                ?.GetMembers("Updated")
                .SingleOrDefault()
        );
    }
}
