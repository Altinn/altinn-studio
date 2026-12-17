using Altinn.Studio.Cli.Upgrade;
using Altinn.Studio.Common.AppTesting;
using Altinn.Studio.Common.Domain.App;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Studioctl.Tests.Upgrade;

/// <summary>
/// C# files that a project compiles come with what their names mean, in the app as the migration sees it, and are
/// parsed as the project says.
/// </summary>
public sealed class CSharpSemanticsTests
{
    private static readonly Derived<ProjectAnalysis> _project = Derived.ByTools<ProjectAnalysis>(
        "test.project",
        "The project",
        (_, _) => Task.FromResult<ProjectAnalysis?>(null)
    );
    private static readonly CSharpFiles _code = new("App/**/*.cs", compiledAs: _project);

    private static AppSnapshot Compiled(TestApp app, CSharpProject? project = null) =>
        UpgradeRun.Snapshot(app).WithAnalysis(_project, project ?? TestProject.Referencing());

    // The type each field of the app is declared with, as the compiler names it, or "?" without semantics.
    // A name the compiler does not know is "unknown" and the name.
    private static TestMigration FieldTypes(string id, List<string> seen, bool fromSource = false) =>
        new(
            id,
            migration =>
            {
                var code = fromSource ? migration.ReadsSource(_code) : migration.Reads(_code);
                migration.Runs(run =>
                {
                    foreach (var file in run.Read(code))
                    {
                        foreach (var field in file.Root.DescendantNodes().OfType<VariableDeclarationSyntax>())
                        {
                            seen.Add(
                                file.Semantics?.GetTypeInfo(field.Type, run.Token).Type switch
                                {
                                    null => "?",
                                    { TypeKind: TypeKind.Error } unknown => $"unknown {unknown.Name}",
                                    var type => type.ToDisplayString(),
                                }
                            );
                        }
                    }
                });
            }
        );

    private static TestMigration Renames(string id, string from, string to, CSharpFiles? files = null) =>
        new(
            id,
            migration =>
            {
                var code = migration.Edits(files ?? _code);
                migration.Runs(run =>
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
                                (_, c) => c.WithIdentifier(SyntaxFactory.Identifier(to).WithTriviaFrom(c.Identifier))
                            )
                        );
                    }
                });
            }
        );

    [Fact]
    public void PartialDeclarationsStayInPathOrderWhenFilesAreAddedOrReplaced()
    {
        var project = TestProject.Referencing();
        var app = UpgradeRun.Snapshot(
            TestApp
                .Empty()
                .WithFile("App/Z.cs", "partial class Model { int Z; }")
                .WithFile("App/B.cs", "partial class Model { int B; }")
        );
        Assert.Equal(["App/B.cs", "App/Z.cs"], Paths(app));
        app = app.With(
            AppPath.Parse("App/A.cs"),
            new AppFileContent(() => "partial class Model { int A; }"u8.ToArray())
        );
        Assert.Equal(["App/A.cs", "App/B.cs", "App/Z.cs"], Paths(app));
        app = app.With(
            AppPath.Parse("App/B.cs"),
            new AppFileContent(() => "partial class Model { int Changed; }"u8.ToArray())
        );
        Assert.Equal(["App/A.cs", "App/B.cs", "App/Z.cs"], Paths(app));

        IEnumerable<string> Paths(AppSnapshot snapshot)
        {
            var code = CompiledCode.Of(snapshot, _code, project);
            var file = snapshot.Find(AppPath.Parse("App/B.cs"));
            Assert.NotNull(file);
            var model = code.Semantics(code.Tree(file));
            Assert.NotNull(model);
            return model.Compilation.SyntaxTrees.Select(source => source.FilePath);
        }
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void OnlyReusesBuildTreesWithTheSnapshotTextAndProjectOptions(bool rewritten, bool differentOptions)
    {
        const string source = "#if PROJECT\nclass Original { }\n#endif\n";
        var snapshot = UpgradeRun.Snapshot(TestApp.Empty().WithFile("App/A.cs", source));
        var file = snapshot.Find(AppPath.Parse("App/A.cs"));
        Assert.NotNull(file);
        var options = CSharpDocument.WithoutProject.WithPreprocessorSymbols("PROJECT");
        var built = CSharpSyntaxTree.ParseText(
            rewritten ? "class Generated { }" : source,
            differentOptions ? CSharpDocument.WithoutProject : options,
            file.Path.Value,
            cancellationToken: TestContext.Current.CancellationToken
        );
        var project = new CSharpProject(
            options,
            TestProject.Referencing(options).WithoutCode,
            sourceTrees: new Dictionary<AppPath, (AppFileContent, SyntaxTree)> { [file.Path] = (file.Content, built) }
        );

        var tree = CompiledCode.Of(snapshot, _code, project).Tree(file);

        Assert.Equal(source, tree.ToString());
        Assert.Equal(options, tree.Options);
        Assert.Equal(!rewritten && !differentOptions, ReferenceEquals(built, tree));
    }

    [Fact]
    public async Task ANameMeansWhatTheFilesCompiledTogetherAndTheReferencesOfTheProjectSay()
    {
        var app = TestApp
            .Empty()
            .WithFile("App/A.cs", "namespace Mine; class A { B _b; Lib.Thing _thing; System.Uri _uri; }\n")
            .WithFile("App/models/B.cs", "namespace Mine; class B { }\n");
        var project = TestProject.Referencing(("Lib", "namespace Lib; public class Thing { }"));
        var seen = new List<string>();

        await UpgradeRun.Of(Compiled(app, project), FieldTypes("reads", seen));

        Assert.Equal(["Mine.B", "Lib.Thing", "System.Uri"], seen.Distinct());
    }

    [Fact]
    public async Task WithoutAProjectValueAFileHasItsTreeAndNoSemantics()
    {
        var app = TestApp.Empty().WithFile("App/A.cs", "class A { int _a; }\n");
        var seen = new List<string>();

        var run = await UpgradeRun.Of(app, FieldTypes("reads", seen));

        Assert.Equal(["?"], seen.Distinct());
        Assert.Equal(StepStatus.Completed, run.Step("reads").Status);
    }

    [Fact]
    public async Task AMigrationSeesWhatNamesMeanInTheAppAsEarlierMigrationsLeftItAndInTheAppBeforeTheUpgrade()
    {
        var app = TestApp
            .Empty()
            .WithFile("App/A.cs", "class A { Old _field; }\n")
            .WithFile("App/Old.cs", "class Old { }\n");
        var now = new List<string>();
        var before = new List<string>();

        await UpgradeRun.Of(
            Compiled(app),
            Renames("renames", "Old", "New"),
            FieldTypes("now", now),
            FieldTypes("before", before, fromSource: true)
        );

        Assert.Equal(["unknown Old"], now.Distinct());
        Assert.Equal(["Old"], before.Distinct());
    }

    [Fact]
    public async Task AFileIsParsedAsTheProjectSays()
    {
        const string code = """
            #if MODERN
            class Modern { }
            #else
            class Legacy { }
            #endif

            """;
        var app = TestApp.Empty().WithFile("App/A.cs", code);
        var modern = TestProject.Referencing(CSharpDocument.WithoutProject.WithPreprocessorSymbols("MODERN"));

        var run = await UpgradeRun.Of(Compiled(app, modern), Renames("renames", "Modern", "Renamed"));

        Assert.Equal(code.Replace("class Modern", "class Renamed", StringComparison.Ordinal), run.Text("App/A.cs"));
    }

    [Fact]
    public async Task SomeOfTheFilesAreCompiledWithTheRestAndShareTheirTrees()
    {
        var one = _code.Only("App/A.cs");
        var mark = new SyntaxAnnotation("test");
        var marks = new TestMigration(
            "marks",
            migration =>
            {
                var code = migration.Edits(_code);
                migration.Runs(run =>
                {
                    foreach (var file in run.Open(code))
                    {
                        var fields = file.Root.DescendantNodes().OfType<FieldDeclarationSyntax>();
                        file.Replace(
                            file.Root.ReplaceNodes(
                                fields,
                                (_, field) =>
                                    field
                                        .WithAdditionalAnnotations(mark)
                                        .WithLeadingTrivia(SyntaxFactory.Comment("/* seen */"))
                            )
                        );
                    }
                });
            }
        );
        var seen = new List<string>();
        var looks = new TestMigration(
            "looks",
            migration =>
            {
                var code = migration.Reads(one);
                migration.Runs(run =>
                {
                    foreach (var file in run.Read(code))
                    {
                        foreach (var field in file.Root.GetAnnotatedNodes(mark).OfType<FieldDeclarationSyntax>())
                        {
                            var type = file.Semantics?.GetTypeInfo(field.Declaration.Type, run.Token).Type;
                            seen.Add($"{file.Path}: {type?.ToDisplayString()}");
                        }
                    }
                });
            }
        );
        var app = TestApp
            .Empty()
            .WithFile("App/A.cs", "class A { B _b; }\n")
            .WithFile("App/B.cs", "class B { A _a; }\n");

        await UpgradeRun.Of(Compiled(app), marks, looks);

        Assert.Equal(["App/A.cs: B"], seen.Distinct());
    }

    [Fact]
    public void AMigrationThatDeclaresSomeFilesOfAProjectWaitsForOneThatEditsAnyOfThem()
    {
        var graph = MigrationGraph.Build([
            Renames("logic", "Old", "New", _code.Only("App/logic/*.cs")),
            Renames("program", "Old", "New", _code.Only("App/Program.cs")),
        ]);

        // The two edit different files, and a name in the one can be declared in the other.
        Assert.Equal([0], graph.WaitsFor(1).Select(wait => wait.Migration));
    }
}
