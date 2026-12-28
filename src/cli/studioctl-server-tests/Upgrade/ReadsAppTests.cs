using System.Collections.Concurrent;
using Altinn.Studio.Cli.Upgrade;
using Altinn.Studio.Cli.Upgrade.Forms;
using Altinn.Studio.Common.AppTesting;
using Altinn.Studio.Common.Domain;
using Altinn.Studio.Common.Domain.App;

namespace Studioctl.Tests.Upgrade;

/// <summary>
/// A migration that reads the app (<c>ReadsApp</c>) gets the domain model's description of the app as the migrations
/// before it left it, and reads the files the description is read from.
/// </summary>
public sealed class ReadsAppTests
{
    private const string V8Project = """
        <Project Sdk="Microsoft.NET.Sdk.Web">
          <PropertyGroup>
            <TargetFramework>net8.0</TargetFramework>
          </PropertyGroup>
          <ItemGroup>
            <PackageReference Include="Altinn.App.Api" Version="8.7.0" />
          </ItemGroup>
        </Project>
        """;

    private static readonly string _v9Project = V8Project
        .Replace("net8.0", "net11.0", StringComparison.Ordinal)
        .Replace("8.7.0", "9.0.0", StringComparison.Ordinal);

    private static readonly RawFiles _project = new(AppPaths.Project);

    // Reads the app twice, and keeps each description it got.
    private static TestMigration ReadsTheApp(string id, ConcurrentQueue<AppDescription> read) =>
        new(
            id,
            migration =>
            {
                var app = migration.ReadsApp();
                migration.Runs(run =>
                {
                    read.Enqueue(run.Read(app));
                    read.Enqueue(run.Read(app));
                });
            }
        );

    private static TestMigration WritesTheProject(string text) =>
        new(
            "writes the project",
            migration =>
            {
                var project = migration.Edits(_project);
                migration.Runs(run =>
                {
                    foreach (var file in run.Open(project))
                        file.Replace(TextContent.From(text).Encode());
                });
            }
        );

    private static TestApp V8App() => TestApp.Empty().WithFile(AppPaths.Project, V8Project);

    [Fact]
    public void ItReadsTheFilesTheDescriptionIsReadFrom()
    {
        var definition = MigrationBuilder.Define(ReadsTheApp("reads the app", []));

        Assert.Equal(AppDescriptionReader.FilePatterns, definition.Reads.Select(kind => kind.Pattern.Value));
        Assert.Empty(definition.Edits);
        Assert.Empty(definition.SourceReads);
    }

    // Every file the reader needs is one the migration declared, so the engine orders it after whatever edits one.
    [Theory]
    [InlineData("App/App.csproj")]
    [InlineData("src/Other.CSPROJ")]
    [InlineData("test/Deep/Folder/Tests.csproj")]
    [InlineData("Directory.Build.props")]
    [InlineData("App/Directory.Build.props")]
    [InlineData("src/Lib/Directory.Packages.props")]
    [InlineData("App/views/Home/Index.cshtml")]
    [InlineData("App/Views/Home/index.cshtml")]
    [InlineData("App/ui/Task_1/Settings.json")]
    [InlineData("App/UI/Task_1/settings.json")]
    [InlineData("deployment/app.yaml")]
    [InlineData(".gitattributes")]
    [InlineData("App/.gitattributes")]
    [InlineData("Dockerfile")]
    [InlineData("App/Dockerfile")]
    public void TheFilesItDeclaresCoverEveryFileTheReaderNeeds(string path)
    {
        var app = AppPath.Parse(path);

        Assert.True(new AppDescriptionReader().Needs(app));
        Assert.Contains(AppInput.Files, files => files.Pattern.Matches(app, ignoreCase: true));
    }

    [Theory]
    [InlineData("App/config/applicationmetadata.json")]
    [InlineData("App/views/Home/Other.cshtml")]
    [InlineData("App/Directory.Build.targets")]
    [InlineData("App/App.csproj.user")]
    [InlineData("App/ui/Settings.json")]
    [InlineData("App/ui/Task_1/layouts/Page.json")]
    [InlineData("src/Dockerfile")]
    public void ItDeclaresNoFileTheReaderDoesNotNeed(string path)
    {
        var app = AppPath.Parse(path);

        Assert.False(new AppDescriptionReader().Needs(app));
        Assert.DoesNotContain(AppInput.Files, files => files.Pattern.Matches(app, ignoreCase: true));
    }

    [Fact]
    public void ItRunsAfterAMigrationThatEditsAFileTheDescriptionIsReadFrom()
    {
        var graph = MigrationGraph.Build([
            WritesTheProject(_v9Project),
            Names.Adds("edits another", Names.A),
            ReadsTheApp("reads the app", []),
        ]);

        Assert.Equal([new Wait(0, Requirement.None, new FilePattern(AppPaths.Project))], graph.WaitsFor(2));
    }

    [Fact]
    public void AMigrationAfterItThatEditsAFileTheDescriptionIsReadFromRunsAfterIt()
    {
        var graph = MigrationGraph.Build([ReadsTheApp("reads the app", []), WritesTheProject(_v9Project)]);

        Assert.Equal([new Wait(0, Requirement.None, null)], graph.WaitsFor(1));
    }

    [Fact]
    public async Task ItGetsTheAppAsTheMigrationsBeforeItLeftIt()
    {
        var read = new ConcurrentQueue<AppDescription>();

        var run = await UpgradeRun.Of(V8App(), WritesTheProject(_v9Project), ReadsTheApp("reads the app", read));

        Assert.IsType<AppDescription.FormsApp.LibraryV8OrEarlier>(UpgradeRun.Snapshot(V8App()).Description);
        Assert.NotEmpty(read);
        Assert.All(
            read,
            description =>
                Assert.Equal(
                    "9-11.0",
                    Assert.IsType<AppDescription.FormsApp.LibraryV9OrLater>(description).BaseImageLine?.Name
                )
        );
        Assert.Equal(StepStatus.Completed, run.Step("reads the app").Status);
    }

    // The engine describes each state of the app once. Runs on the same state, the second run on the result among
    // them, share what it described.
    [Fact]
    public async Task TheDescriptionOfAStateOfTheAppIsWorkedOutOnce()
    {
        var read = new ConcurrentQueue<AppDescription>();

        var run = await UpgradeRun.Of(
            V8App(),
            WritesTheProject(_v9Project),
            ReadsTheApp("reads the app", read),
            ReadsTheApp("reads the app too", read)
        );

        // Two migrations, each run once by the upgrade and once more on its result, each reading twice.
        Assert.Equal(8, read.Count);
        Assert.All(read, description => Assert.Same(run.Result.Description, description));
    }

    [Fact]
    public void ASnapshotThatChangesAFileTheDescriptionIsReadFromIsDescribedAgain()
    {
        var before = UpgradeRun.Snapshot(V8App());
        var after = before.With(AppPath.Parse(AppPaths.Project), new AppFileContent(TextContent.From(_v9Project)));

        Assert.Same(before.Description, before.Description);
        Assert.IsType<AppDescription.FormsApp.LibraryV8OrEarlier>(before.Description);
        Assert.IsType<AppDescription.FormsApp.LibraryV9OrLater>(after.Description);
    }

    [Fact]
    public async Task AMigrationThatDidNotDeclareItCannotReadTheApp()
    {
        AppInput? declaredByAnother = null;
        var declares = new TestMigration(
            "declares",
            migration =>
            {
                declaredByAnother = migration.ReadsApp();
                migration.Runs(_ => { });
            }
        );
        var borrows = new TestMigration(
            "borrows",
            migration =>
            {
                migration.Reads(FormsAppFiles.Project);
                migration.Runs(run =>
                    run.Read(declaredByAnother ?? throw new InvalidOperationException("Not declared yet."))
                );
            }
        );

        var run = await UpgradeRun.Of(V8App(), declares, borrows);

        Assert.Equal(StepStatus.Failed, run.Step("borrows").Status);
    }
}
