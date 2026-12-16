using System.Text;
using Altinn.Studio.Cli.UpgradeV2;
using Altinn.Studio.Common.AppTesting;
using Altinn.Studio.Common.Domain.App;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Studioctl.Tests.UpgradeV2;

/// <summary>A migration gets C# files as syntax trees and changes one by giving it another tree.</summary>
public sealed class CSharpFilesTests
{
    private static readonly CSharpFiles _code = new("App/**/*.cs");

    private static TestMigration Migration(string id, Action<MigrationRun, CSharpEdit> run) =>
        new(
            id,
            migration =>
            {
                var code = migration.Edits(_code);
                migration.Runs(migrationRun => run(migrationRun, code));
            }
        );

    // Renames every class named as given, which changes nothing once none is named so.
    private static TestMigration Renames(string id, string from, string to, SyntaxAnnotation? mark = null) =>
        Migration(
            id,
            (run, code) =>
            {
                foreach (var file in run.Open(code))
                {
                    var classes = file
                        .Root.DescendantNodes()
                        .OfType<ClassDeclarationSyntax>()
                        .Where(c => c.Identifier.Text == from);
                    file.Replace(
                        file.Root.ReplaceNodes(
                            classes,
                            (_, current) =>
                            {
                                var renamed = current.WithIdentifier(
                                    SyntaxFactory.Identifier(to).WithTriviaFrom(current.Identifier)
                                );
                                return mark is null ? renamed : renamed.WithAdditionalAnnotations(mark);
                            }
                        )
                    );
                }
            }
        );

    [Fact]
    public async Task AFileGetsTheTextOfItsNewTreeAndAFileWhoseTreeSaysTheSameIsLeft()
    {
        var app = TestApp
            .Empty()
            .WithFile("App/A.cs", "class  Old { }  // kept\n")
            .WithFile("App/B.cs", "class Other { }\n");

        var run = await UpgradeRun.Of(app, Renames("renames", "Old", "New"));

        Assert.Equal("class  New { }  // kept\n", run.Text("App/A.cs"));
        Assert.Equal(["App/A.cs"], run.Step("renames").ChangedFiles.Select(path => path.Value));
    }

    [Fact]
    public async Task ALaterMigrationGetsTheTreeAnEarlierOneLeftWithItsAnnotations()
    {
        var mark = new SyntaxAnnotation("test");
        var marked = new List<string>();
        var looks = Migration(
            "looks",
            (run, code) =>
                marked.AddRange(
                    run.Open(code).SelectMany(file => file.Root.GetAnnotatedNodes(mark)).Select(node => node.ToString())
                )
        );

        var run = await UpgradeRun.Of(
            TestApp.Empty().WithFile("App/A.cs", "class Old { }\n"),
            Renames("renames", "Old", "New", mark),
            looks
        );

        Assert.Equal("class New { }\n", run.Text("App/A.cs"));
        Assert.Contains("class New { }", marked);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AFileIsWrittenInTheEncodingItWasReadIn(bool utf8WithMark)
    {
        const string code = "class Old { } // blåbær\n";
        byte[] bytes = utf8WithMark
            ? [.. Encoding.UTF8.GetPreamble(), .. Encoding.UTF8.GetBytes(code)]
            : Encoding.Latin1.GetBytes(code);
        var app = TestApp.Empty().WithFile("App/A.cs", bytes);

        var run = await UpgradeRun.Of(app, Renames("renames", "Old", "New"));

        var written = run.Result.Find(AppPath.Parse("App/A.cs"))?.Content.Bytes.ToArray() ?? [];
        byte[] expected = utf8WithMark
            ?
            [
                .. Encoding.UTF8.GetPreamble(),
                .. Encoding.UTF8.GetBytes(code.Replace("Old", "New", StringComparison.Ordinal)),
            ]
            : Encoding.Latin1.GetBytes(code.Replace("Old", "New", StringComparison.Ordinal));
        Assert.Equal(expected, written);
    }

    [Fact]
    public async Task CodeThatDoesNotCompileIsStillATree()
    {
        var app = TestApp.Empty().WithFile("App/A.cs", "class Old { void M( { }\n");

        var run = await UpgradeRun.Of(app, Renames("renames", "Old", "New"));

        Assert.Equal("class New { void M( { }\n", run.Text("App/A.cs"));
    }

    [Fact]
    public async Task AMigrationCreatesAndDeletesCSharpFiles()
    {
        var replaces = Migration(
            "replaces",
            (run, code) =>
            {
                if (run.Open(code).FirstOrDefault(file => file.Path.Value == "App/Old.cs") is not { } old)
                    return;
                run.Delete(old);
                run.Create(code, AppPath.Parse("App/logic/New.cs"), "class New { }\n");
            }
        );
        var seen = new List<string>();
        var reads = new TestMigration(
            "reads",
            migration =>
            {
                var code = migration.Reads(_code);
                migration.Runs(run => seen.AddRange(run.Read(code).Select(file => file.Path.Value)));
            }
        );

        var run = await UpgradeRun.Of(TestApp.Empty().WithFile("App/Old.cs", "class Old { }\n"), replaces, reads);

        Assert.Null(run.Result.Find(AppPath.Parse("App/Old.cs")));
        Assert.Equal("class New { }\n", run.Text("App/logic/New.cs"));
        Assert.Equal(["App/logic/New.cs"], seen.Distinct());
    }

    [Fact]
    public async Task ParsesCSharp15UnionsWithoutAProject()
    {
        var errors = new List<Diagnostic>();
        var reads = new TestMigration(
            "reads",
            migration =>
            {
                var code = migration.Reads(_code);
                migration.Runs(run =>
                {
                    foreach (var file in run.Read(code))
                        errors.AddRange(file.Root.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error));
                });
            }
        );

        await UpgradeRun.Of(
            TestApp.Empty().WithFile("App/Pet.cs", "public record Cat; public record Dog; public union Pet(Cat, Dog);"),
            reads
        );

        Assert.Empty(errors);
    }
}
