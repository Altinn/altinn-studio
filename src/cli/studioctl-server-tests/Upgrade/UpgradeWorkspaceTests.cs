using Altinn.Studio.Cli.Upgrade;
using Altinn.Studio.Common.Domain.App;
using Studioctl.Tests.Upgrade.v8Tov9;

namespace Studioctl.Tests.Upgrade;

public sealed class UpgradeWorkspaceTests
{
    [Fact]
    public void InterruptedPublicationPreservesTheMappingUntilAllSourcePagesAreGone()
    {
        using var app = new TempAppFolder();
        app.Write("ui/z/layouts/Page.json", "{}");
        app.Write("ui/layout-sets.json", "{}");
        using var workspace = UpgradeWorkspace.Create(app.Root, CancellationToken.None);
        var writer = workspace.Journal.For("move");
        writer.Delete(Path.Join(workspace.Root, "App/ui/z/layouts/Page.json"));
        writer.Delete(Path.Join(workspace.Root, "App/ui/layout-sets.json"));
        var candidate = workspace.InspectCandidate(CancellationToken.None);

        Assert.Throws<OperationCanceledException>(() =>
            workspace.Apply(candidate, CancellationToken.None, _ => throw new OperationCanceledException())
        );

        Assert.False(File.Exists(Path.Join(app.Root, "App/ui/z/layouts/Page.json")));
        Assert.Equal("{}", app.Read("ui/layout-sets.json"));
    }

    [Theory]
    [InlineData("bin")]
    [InlineData("obj")]
    public void TaskFoldersAreSourceEvenWhenNamedLikeBuildOutputs(string id)
    {
        using var app = new TempAppFolder();
        app.Write("App.csproj", "<Project/>");
        app.Write($"{id}/output", "build");
        app.Write($"ui/{id}/layouts/Page.json", "{}");
        using var workspace = UpgradeWorkspace.Create(app.Root, CancellationToken.None);
        Assert.DoesNotContain($"App/{id}/output", workspace.Source.Files.Keys);
        Assert.Contains($"App/ui/{id}/layouts/Page.json", workspace.Source.Files.Keys);
        Assert.True(File.Exists(Path.Join(workspace.Root, $"App/ui/{id}/layouts/Page.json")));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PublicationRemovesOnlyPlannedEmptyFolders(bool addedChild)
    {
        using var app = new TempAppFolder();
        app.Write("ui/old/layouts/Page.json", "{}");
        using var workspace = UpgradeWorkspace.Create(app.Root, CancellationToken.None);
        var writer = workspace.Journal.For("move");
        var candidateFolder = Path.Join(workspace.Root, "App/ui/old");
        writer.Delete(Path.Join(candidateFolder, "layouts/Page.json"));
        workspace.Journal.Apply(
            "move",
            new MigrationResult(retirements: [new(candidateFolder, IncludeEmptyDescendants: true)])
        );
        var candidate = workspace.InspectCandidate(CancellationToken.None);

        Assert.Equal(["App/ui/old/layouts", "App/ui/old"], candidate.RetiredDirectories);
        var source = Path.Join(app.Root, "App/ui/old");
        Assert.True(Directory.Exists(source));
        if (addedChild)
            Directory.CreateDirectory(Path.Join(source, "new"));

        workspace.Apply(candidate, CancellationToken.None, null);

        Assert.False(Directory.Exists(Path.Join(source, "layouts")));
        Assert.Equal(addedChild, Directory.Exists(source));
        Assert.Equal(addedChild, Directory.Exists(Path.Join(source, "new")));
        Assert.True(Directory.Exists(Path.Join(app.Root, "App/ui")));
    }

    [Fact]
    public void OnlyLegacyImportersMayProposeUnownedWrites()
    {
        using var app = new TempAppFolder();
        using var workspace = UpgradeWorkspace.Create(app.Root, CancellationToken.None);
        File.WriteAllText(Path.Join(workspace.Root, "unowned"), "output");
        foreach (var target in Enum.GetValues<UpgradeTarget>())
        {
            var request = new UpgradeRequest(app.Root, target);
            var migrations = UpgradeMigrations.For(request, TextWriter.Null, TextWriter.Null, null);
            if (target is UpgradeTarget.FrontendV4 or UpgradeTarget.BackendV8)
                Assert.Equal(
                    "unowned",
                    Assert.Single(workspace.InspectCandidate(CancellationToken.None, migrations).Changes).Path
                );
            else
                Assert.Throws<InvalidDataException>(() =>
                    workspace.InspectCandidate(CancellationToken.None, migrations)
                );
        }
    }

    [Fact]
    public void PreviewUsesTheWorkingTreeAndDiscardsAllWrites()
    {
        using var app = new TempAppFolder();
        app.Write(
            "App.csproj",
            """<Project><ItemGroup><PackageReference Include="Altinn.App.Api" Version="8.8.0"/></ItemGroup></Project>"""
        );
        app.Write("Program.cs", "original");
        app.CommitEverything();
        app.Write("Program.cs", "local edit");
        app.Write("untracked.json", "{}");
        app.Write("obj/source.txt", "original artifact");
        string scratch;
        using (var workspace = UpgradeWorkspace.Create(app.Root, CancellationToken.None))
        {
            scratch = workspace.Root;
            Assert.IsType<AppDescription.FormsApp.V8>(workspace.Source.Description);
            Assert.False(Directory.Exists(Path.Join(scratch, ".git")));
            Assert.False(Directory.Exists(Path.Join(scratch, "App", "obj")));
            var file = Path.Join(scratch, "App", "Program.cs");
            Assert.Equal("local edit", File.ReadAllText(file));
            var writer = workspace.Journal.For("preview");
            writer.Write(file, "proposed edit");
            writer.Delete(Path.Join(scratch, "App", "untracked.json"));
            var plan = workspace.InspectCandidate(CancellationToken.None);
            Assert.NotEqual(workspace.Source.Digest, plan.Digest);
            Assert.Equal(["replace", "delete"], plan.Changes.Select(change => change.Operation));
        }
        Assert.False(Directory.Exists(scratch));
        Assert.Equal("local edit", app.Read("Program.cs"));
        Assert.Equal("{}", app.Read("untracked.json"));
        Assert.Equal("original artifact", app.Read("obj/source.txt"));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("<Project>")]
    public void RejectsLossOfAPreviouslyReadableProject(string? invalid)
    {
        using var app = new TempAppFolder();
        app.Write("App.csproj", "<Project/>");
        using var workspace = UpgradeWorkspace.Create(app.Root, CancellationToken.None);
        var file = Path.Join(workspace.Root, "App", "App.csproj");
        var writer = workspace.Journal.For("project");
        if (invalid is null)
            writer.Delete(file);
        else
            writer.Write(file, invalid);
        Assert.Throws<InvalidDataException>(() => workspace.InspectCandidate(CancellationToken.None));
        Assert.Equal("<Project/>", app.Read("App.csproj"));
    }

    [Fact]
    public void ConcurrentEditsRejectTheWholePlanBeforeWriting()
    {
        using var app = new TempAppFolder();
        app.Write("a", "original");
        app.Write("z", "original");
        using var workspace = UpgradeWorkspace.Create(app.Root, CancellationToken.None);
        var writer = workspace.Journal.For("edit");
        writer.Delete(Path.Join(workspace.Root, "App", "a"));
        writer.Write(Path.Join(workspace.Root, "App", "z"), "candidate");
        var plan = workspace.InspectCandidate(CancellationToken.None);
        app.Write("z", "concurrent");
        Assert.Throws<IOException>(() => workspace.Apply(plan, CancellationToken.None));
        Assert.Equal("concurrent", app.Read("z"));
        Assert.Equal("original", app.Read("a"));
    }

    [Fact]
    public void AFileMadeReadOnlyAfterPlanningBlocksTheEntireWriteSet()
    {
        using var app = new TempAppFolder();
        app.Write("a", "original");
        var file = app.Write("z", "original");
        using var workspace = UpgradeWorkspace.Create(app.Root, CancellationToken.None);
        var writer = workspace.Journal.For("edit");
        writer.Write(Path.Join(workspace.Root, "App", "a"), "first");
        writer.Write(Path.Join(workspace.Root, "App", "z"), "last");
        var plan = workspace.InspectCandidate(CancellationToken.None);
        var attributes = File.GetAttributes(file);
        try
        {
            File.SetAttributes(file, attributes | FileAttributes.ReadOnly);
            var applied = new List<string>();
            Assert.Throws<UnauthorizedAccessException>(() =>
                workspace.Apply(plan, CancellationToken.None, applied.Add)
            );
            Assert.Empty(applied);
            Assert.Equal("original", app.Read("a"));
            Assert.Equal("original", app.Read("z"));
        }
        finally
        {
            File.SetAttributes(file, attributes);
        }
    }

    [Fact]
    public void ApplicationRecordsActualChangesAndASecondPlanIsEmpty()
    {
        using var app = new TempAppFolder();
        app.Write("old", "original");
        using var workspace = UpgradeWorkspace.Create(app.Root, CancellationToken.None);
        var writer = workspace.Journal.For("move");
        writer.Delete(Path.Join(workspace.Root, "App", "old"));
        writer.Write(Path.Join(workspace.Root, "App", "new"), "original");
        var plan = workspace.InspectCandidate(CancellationToken.None);
        var applied = new List<string>();
        workspace.Apply(plan, CancellationToken.None, applied.Add);
        Assert.Equal(["App/new", "App/old"], applied);
        Assert.False(File.Exists(Path.Join(app.Root, "App", "old")));
        Assert.Equal("original", app.Read("new"));
        using var second = UpgradeWorkspace.Create(app.Root, CancellationToken.None);
        Assert.Equal(plan.Digest, second.Source.Digest);
        Assert.Empty(second.InspectCandidate(CancellationToken.None).Changes);
    }
}
