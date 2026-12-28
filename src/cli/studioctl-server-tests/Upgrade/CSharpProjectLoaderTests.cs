using Altinn.Studio.Cli.Upgrade;
using Altinn.Studio.Cli.Upgrade.Forms;
using Altinn.Studio.Cli.Upgrade.V8ToV9;
using Altinn.Studio.Common.AppTesting;
using Altinn.Studio.Common.Domain.App;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Studioctl.Tests.Upgrade;

/// <summary>
/// The project of an app is loaded with a real restore and MSBuild, in the private folder of the upgrade, and what
/// it gives is what the compiler says about the code.
/// </summary>
public sealed class CSharpProjectLoaderTests
{
    private const string Pattern = "App/**/*.cs";

    private static readonly TestApp _app = TestApp
        .Empty()
        .WithFile(
            "App/App.csproj",
            """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <TargetFramework>net10.0</TargetFramework>
                <OutputType>Library</OutputType>
                <ImplicitUsings>enable</ImplicitUsings>
                <DefineConstants>$(DefineConstants);FROM_PROJECT</DefineConstants>
              </PropertyGroup>
              <ItemGroup>
                <Compile Remove="skipped/**" />
              </ItemGroup>
            </Project>
            """
        )
        .WithFile(
            "App/logic/Thing.cs",
            """
            namespace Mine;

            public class Thing
            {
            #if FROM_PROJECT
                private readonly List<Other> _others = [];
            #else
                private readonly int _others;
            #endif
            }
            """
        )
        .WithFile("App/models/Other.cs", "namespace Mine; public class Other { }\n")
        .WithFile("App/skipped/Old.cs", "namespace Mine; public class Old { Thing _thing; }\n");

    [Fact]
    public async Task AFileIsParsedAndItsNamesMeanWhatTheProjectSays()
    {
        var project = Derived.ByTools<ProjectAnalysis>(
            "test.project",
            "The project",
            async (run, folder) =>
            {
                var loaded = await CSharpProjectLoader.Load(
                    folder,
                    AppPath.Parse("App/App.csproj"),
                    new FilePattern(Pattern),
                    run.Token
                );
                Assert.Empty(loaded.Failures);
                Assert.DoesNotContain(
                    loaded.Compilation?.GetDiagnostics(run.Token) ?? [],
                    diagnostic => diagnostic.Severity == DiagnosticSeverity.Error
                );
                return loaded.Analysis;
            }
        );
        var code = new CSharpFiles(Pattern, compiledAs: project);
        var fields = new List<string>();
        var reads = new TestMigration(
            "reads",
            migration =>
            {
                var files = migration.Reads(code);
                migration.Runs(run =>
                {
                    foreach (var file in run.Read(files))
                    {
                        foreach (var field in file.Root.DescendantNodes().OfType<VariableDeclarationSyntax>())
                        {
                            var type = file.Semantics?.GetTypeInfo(field.Type, run.Token).Type;
                            fields.Add($"{file.Path}: {type?.ToDisplayString() ?? "no semantics"}");
                        }
                    }
                });
            }
        );

        var run = await UpgradeRun.Of(_app, reads);

        // List is known without a using directive, which the build adds for a project with implicit usings. The
        // file the project leaves out is read, and no name in it means anything.
        Assert.Equal(
            ["App/logic/Thing.cs: System.Collections.Generic.List<Mine.Other>", "App/skipped/Old.cs: no semantics"],
            fields.Distinct()
        );
        Assert.Equal(StepStatus.Completed, run.Step("reads").Status);
    }

    [Fact]
    public async Task AProjectThatCannotBeRestoredLoadsWithWhatWentWrong()
    {
        var app = TestApp
            .Empty()
            .WithFile(
                "App/App.csproj",
                """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net10.0</TargetFramework>
                  </PropertyGroup>
                  <ItemGroup>
                    <PackageReference Include="Altinn.Studio.NoSuchPackage" Version="0.0.1" />
                  </ItemGroup>
                </Project>
                """
            )
            .WithFile("App/Program.cs", "class Program { }\n");
        using var toolFolder = new ToolFolder();

        var loaded = await toolFolder.Use(
            UpgradeRun.Snapshot(app),
            folder =>
                CSharpProjectLoader.Load(
                    folder,
                    AppPath.Parse("App/App.csproj"),
                    new FilePattern(Pattern),
                    TestContext.Current.CancellationToken
                ),
            TestContext.Current.CancellationToken
        );

        Assert.Contains(
            loaded.Failures,
            failure => failure.StartsWith("dotnet restore exited with", StringComparison.Ordinal)
        );
        Assert.NotNull(V8Code.Project.Problem(loaded, TestContext.Current.CancellationToken));
    }

    [Theory]
    [InlineData("v7", "Interface", "IProcessEngine")]
    [InlineData("v8", "Features", "IProcessTaskEnd")]
    public void OnlyTheTypeInCoreIdentifiesTheAppLibrary(string version, string area, string name)
    {
        var project = new FormsProject(version, $"Altinn.App.Core.{area}.{name}");
        var code = $"namespace Altinn.App.Core.{area}; public interface {name} {{ }}";
        var other = ("Altinn.App.PlatformServices", code);

        Assert.Null(Problem(TestProject.Referencing(("Altinn.App.Core", code), other)));
        Assert.NotNull(Problem(TestProject.Referencing(other)));

        string? Problem(CSharpProject app) =>
            project.Problem(
                new LoadedCSharpProject(app.WithoutCode, new ProjectAnalysis(null, null), []),
                TestContext.Current.CancellationToken
            );
    }

    [Fact]
    public void AV8ProjectHasAValueOnlyWhenTheAppCompilesAgainstV8OfTheAppLibrary()
    {
        const string v8 = "namespace Altinn.App.Core.Features; public interface IProcessTaskEnd { }";
        var withV8 = TestProject.Referencing(("Altinn.App.Core", v8)).WithoutCode;
        var withoutV8 = TestProject.Referencing().WithoutCode;

        Assert.Null(Problem(withV8, "class A : Altinn.App.Core.Features.IProcessTaskEnd { }"));
        Assert.Contains("does not compile", Problem(withV8, "class A : Missing { }"), StringComparison.Ordinal);
        Assert.Contains("does not find v8", Problem(withoutV8, "class A { }"), StringComparison.Ordinal);
        Assert.Contains(
            "No SDK",
            V8Code.Project.Problem(
                new LoadedCSharpProject(withoutV8, new ProjectAnalysis(null, null), ["No SDK"]),
                TestContext.Current.CancellationToken
            ),
            StringComparison.Ordinal
        );
        Assert.NotNull(
            V8Code.Project.Problem(
                new LoadedCSharpProject(null, new ProjectAnalysis(null, null), []),
                TestContext.Current.CancellationToken
            )
        );

        static string? Problem(CSharpCompilation project, string code) =>
            V8Code.Project.Problem(
                new LoadedCSharpProject(
                    project.AddSyntaxTrees(
                        CSharpSyntaxTree.ParseText(code, cancellationToken: TestContext.Current.CancellationToken)
                    ),
                    new ProjectAnalysis(null, null),
                    []
                ),
                TestContext.Current.CancellationToken
            );
    }
}
