using System.Text;
using Altinn.Studio.Cli.Upgrade;
using Altinn.Studio.Common.Domain.App;
using Studioctl.Tests.Upgrade.v8Tov9;

namespace Studioctl.Tests.Upgrade;

public sealed class UpgradeWorkspaceTests
{
    [Theory]
    [InlineData(true, FileShare.Read)]
    [InlineData(true, FileShare.ReadWrite)]
    [InlineData(false, FileShare.Read)]
    [InlineData(false, FileShare.ReadWrite | FileShare.Delete)]
    public void WindowsFileLockStopsPublicationBeforeTheFirstEdit(bool delete, FileShare share)
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Requires Windows file sharing.");
        using var app = new TempAppFolder();
        app.Write("a.txt", "original");
        var locked = app.Write("b.txt", "keep");
        using var workspace = UpgradeWorkspace.Create(app.Root, CancellationToken.None);
        WriteText(workspace, "rule", "App/a.txt", "updated");
        const string second = "App/b.txt";
        if (delete)
            DeleteFile(workspace, "rule", second);
        else
            WriteText(workspace, "rule", second, "replacement");
        var candidate = workspace.InspectCandidate(CancellationToken.None);
        var applied = new List<string>();

        using (File.Open(locked, FileMode.Open, FileAccess.Read, share))
        {
            var error = Assert.Throws<IOException>(() =>
                workspace.Apply(candidate, CancellationToken.None, applied.Add)
            );
            Assert.Contains("b.txt", error.Message, StringComparison.Ordinal);
            Assert.Empty(applied);
            Assert.Equal("original", app.Read("a.txt"));
            Assert.Equal("keep", app.Read("b.txt"));
        }

        workspace.Apply(candidate, CancellationToken.None);
        Assert.Equal("updated", app.Read("a.txt"));
        if (delete)
            Assert.False(File.Exists(locked));
        else
            Assert.Equal("replacement", app.Read("b.txt"));
    }

    [Fact]
    public void WindowsReaderSharingDeleteDoesNotBlockDeletion()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Requires Windows file sharing.");
        using var app = new TempAppFolder();
        var path = app.Write("old.txt", "original");
        using var workspace = UpgradeWorkspace.Create(app.Root, CancellationToken.None);
        DeleteFile(workspace, "rule", "App/old.txt");
        var candidate = workspace.InspectCandidate(CancellationToken.None);

        using (File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete))
            workspace.Apply(candidate, CancellationToken.None);

        Assert.False(File.Exists(path));
    }

    [Fact]
    public void InterruptedPublicationPreservesTheMappingUntilAllSourcePagesAreGone()
    {
        using var app = new TempAppFolder();
        app.Write("ui/z/layouts/Page.json", "{}");
        app.Write("ui/layout-sets.json", "{}");
        using var workspace = UpgradeWorkspace.Create(app.Root, CancellationToken.None);
        DeleteFile(workspace, "move", "App/ui/z/layouts/Page.json");
        DeleteFile(workspace, "move", "App/ui/layout-sets.json");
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
        var candidateFolder = AppPath.Parse("App/ui/old");
        workspace.ApplyEdits(
            "move",
            [
                WorkspaceEdit.Delete(candidateFolder.Combine("layouts/Page.json"), "{}"u8.ToArray()),
                WorkspaceEdit.DeleteDirectory(candidateFolder, recursive: true),
            ]
        );
        Assert.Equal(["App/ui/old/layouts", "App/ui/old"], workspace.DeletedDirectories());
        var candidate = workspace.InspectCandidate(CancellationToken.None);

        Assert.Equal(["App/ui/old/layouts", "App/ui/old"], candidate.DeletedDirectories);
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
                    Assert.Single(migrations.InspectCandidate(workspace, CancellationToken.None).Changes).Path
                );
            else
                Assert.Throws<InvalidDataException>(() =>
                    migrations.InspectCandidate(workspace, CancellationToken.None)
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
            Assert.IsType<AppDescription.FormsApp.LibraryV8OrEarlier>(workspace.Source.Description);
            Assert.False(Directory.Exists(Path.Join(scratch, ".git")));
            Assert.False(Directory.Exists(Path.Join(scratch, "App", "obj")));
            var file = Path.Join(scratch, "App", "Program.cs");
            Assert.Equal("local edit", File.ReadAllText(file));
            WriteText(workspace, "preview", "App/Program.cs", "proposed edit");
            DeleteFile(workspace, "preview", "App/untracked.json");
            var plan = workspace.InspectCandidate(CancellationToken.None);
            Assert.NotEqual(workspace.Source.Files, plan.Files);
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
        const string file = AppPaths.Project;
        if (invalid is null)
            DeleteFile(workspace, "project", file);
        else
            WriteText(workspace, "project", file, invalid);
        Assert.Throws<InvalidDataException>(() => workspace.InspectCandidate(CancellationToken.None));
        Assert.Equal("<Project/>", app.Read("App.csproj"));
    }

    [Fact]
    public void ApplicationRecordsActualChangesAndASecondPlanIsEmpty()
    {
        using var app = new TempAppFolder();
        app.Write("old", "original");
        using var workspace = UpgradeWorkspace.Create(app.Root, CancellationToken.None);
        DeleteFile(workspace, "move", "App/old");
        WriteText(workspace, "move", "App/new", "original");
        var plan = workspace.InspectCandidate(CancellationToken.None);
        var applied = new List<string>();
        workspace.Apply(plan, CancellationToken.None, applied.Add);
        Assert.Equal(["App/new", "App/old"], applied);
        Assert.False(File.Exists(Path.Join(app.Root, "App", "old")));
        Assert.Equal("original", app.Read("new"));
        using var second = UpgradeWorkspace.Create(app.Root, CancellationToken.None);
        Assert.Equal(plan.Files, second.Source.Files);
        Assert.Empty(second.InspectCandidate(CancellationToken.None).Changes);
    }

    [Fact]
    public void ComposesRevisionsIntoOneChangeAndDropsRevertedEdits()
    {
        using var app = new TempAppFolder();
        app.Write("a", "original");
        using var workspace = UpgradeWorkspace.Create(app.Root, CancellationToken.None);
        const string file = "App/a";
        const string temporary = file + ".tmp";
        WriteText(workspace, "first", file, "one");
        WriteText(workspace, "first", temporary, "transient");
        WriteText(workspace, "second", file, "two");
        WriteText(workspace, "first", file, "three");
        DeleteFile(workspace, "second", temporary);
        WriteText(workspace, "no-op", file, "three");
        var candidate = workspace.InspectCandidate(CancellationToken.None);
        var change = Assert.Single(candidate.Changes);
        Assert.Equal("App/a", change.Path);
        Assert.Equal(["first", "second"], change.Owners);
        Assert.Equal("original", app.Read("a"));
        workspace.Apply(candidate, CancellationToken.None);
        Assert.Equal("three", app.Read("a"));
    }

    [Theory]
    [InlineData("created")]
    [InlineData("modified")]
    [InlineData("deleted")]
    [InlineData("after-rule")]
    public void RejectsUnattributedToolSideEffects(string operation)
    {
        using var app = new TempAppFolder();
        app.Write("a", "original");
        using var workspace = UpgradeWorkspace.Create(app.Root, CancellationToken.None);
        var file = Path.Join(workspace.Root, "App", "a");
        if (operation == "after-rule")
            WriteText(workspace, "rule", "App/a", "owned");
        if (operation == "deleted")
            File.Delete(file);
        else
            File.WriteAllText(operation == "created" ? file + ".new" : file, "unowned");
        Assert.Throws<InvalidDataException>(() => workspace.InspectCandidate(CancellationToken.None));
        Assert.Equal("original", app.Read("a"));
    }

    [Fact]
    public void AToolWriteCannotBeClaimedByTheNextRule()
    {
        using var app = new TempAppFolder();
        app.Write("a", "original");
        using var workspace = UpgradeWorkspace.Create(app.Root, CancellationToken.None);
        var file = Path.Join(workspace.Root, "App", "a");
        File.WriteAllText(file, "foreign");
        Assert.Throws<InvalidDataException>(() => WriteText(workspace, "next", "App/a", "claimed"));
        Assert.Equal("foreign", File.ReadAllText(file));
    }

    [Fact]
    public void PreflightsTheEntireBatchBeforeChangingTheFirstDocument()
    {
        using var app = new TempAppFolder();
        app.Write("a", "original");
        using var workspace = UpgradeWorkspace.Create(app.Root, CancellationToken.None);
        var file = AppPath.Parse("App/a");
        var create = WorkspaceEdit.Create(AppPath.Parse("App/a.new"), [1]);
        var stale = WorkspaceEdit.Replace(file, [2], [3]);
        var reserved = WorkspaceEdit.Create(AppPath.Parse(".git/new"), [4]);
        Assert.Throws<InvalidDataException>(() => workspace.ApplyEdits("rule", [create, stale]));
        Assert.Throws<InvalidDataException>(() => workspace.ApplyEdits("rule", [create, reserved]));
        Assert.Throws<InvalidDataException>(() => workspace.ApplyEdits("rule", [create, create]));
        Assert.False(File.Exists(UpgradeWorkspace.ResolvePath(workspace.Root, create.Path)));
        Assert.False(File.Exists(Path.Join(workspace.Root, ".git", "new")));
        Assert.Empty(workspace.InspectCandidate(CancellationToken.None).Changes);
    }

    [Fact]
    public void CanonicalizesExistingPathsAndRejectsCaseCollisionsOnCaseInsensitiveFilesystems()
    {
        using var app = new TempAppFolder();
        var original = "original"u8.ToArray();
        var actual = app.Write("config/ApplicationMetadata.json", "original");
        var source = UpgradeWorkspace.HashFiles(app.Root, TestContext.Current.CancellationToken);
        using var workspace = UpgradeWorkspace.ForDirectory(app.Root, source, caseInsensitive: true);
        var lowercase = AppPath.Parse("App/config/applicationmetadata.json");

        // Editing through a different casing updates the observed on-disk path cleanly.
        workspace.ApplyEdits("rule", [WorkspaceEdit.Replace(lowercase, original, "updated"u8.ToArray())]);
        Assert.Equal("updated", File.ReadAllText(actual));
        var change = Assert.Single(
            workspace.VerifyChanges(UpgradeWorkspace.HashFiles(app.Root, TestContext.Current.CancellationToken))
        );
        Assert.Equal("App/config/ApplicationMetadata.json", change.Path);

        // Creating a file whose path differs only in case from an existing entry is rejected.
        Assert.Throws<InvalidDataException>(() =>
            workspace.ApplyEdits("collision", [WorkspaceEdit.Create(lowercase, "clobber"u8.ToArray())])
        );
        Assert.Throws<InvalidDataException>(() =>
            workspace.ApplyEdits(
                "batch",
                [
                    WorkspaceEdit.Create(AppPath.Parse("App/new.txt"), [1]),
                    WorkspaceEdit.Create(AppPath.Parse("App/NEW.txt"), [2]),
                ]
            )
        );
    }

    [Fact]
    public void RejectsLaterEditsThatInvalidateAPreviousRuleGuard()
    {
        using var app = new TempAppFolder();
        var original = "v1"u8.ToArray();
        app.Write("a", "v1");
        using var workspace = UpgradeWorkspace.Create(app.Root, CancellationToken.None);
        var file = AppPath.Parse("App/a");
        var first = "keep:v2"u8.ToArray();
        var compatible = "keep:v3"u8.ToArray();

        workspace.ApplyEdits(
            "guard",
            [WorkspaceEdit.Replace(file, original, first, acceptsLaterRevision: bytes => bytes.StartsWith("keep:"u8))]
        );
        workspace.ApplyEdits("compatible", [WorkspaceEdit.Replace(file, first, compatible)]);

        Assert.Throws<InvalidDataException>(() =>
            workspace.ApplyEdits("clobber", [WorkspaceEdit.Replace(file, compatible, "broken"u8.ToArray())])
        );
        Assert.Throws<InvalidDataException>(() =>
            workspace.ApplyEdits("delete", [WorkspaceEdit.Delete(file, compatible)])
        );

        Assert.Equal("keep:v3", File.ReadAllText(UpgradeWorkspace.ResolvePath(workspace.Root, file)));
        var change = Assert.Single(workspace.InspectCandidate(CancellationToken.None).Changes);
        Assert.Equal(["guard", "compatible"], change.Owners);
    }

    [Fact]
    public void DisposesScratchCleanlyWhenSourceContainsReadOnlyFiles()
    {
        using var app = new TempAppFolder();
        var sourceFile = app.Write("readonly.txt", "locked");
        File.SetAttributes(sourceFile, File.GetAttributes(sourceFile) | FileAttributes.ReadOnly);
        string scratchRoot;
        try
        {
            using var workspace = UpgradeWorkspace.Create(app.Root, CancellationToken.None);
            scratchRoot = workspace.Root;
            var copied = Path.Join(scratchRoot, "App", "readonly.txt");
            File.SetAttributes(copied, File.GetAttributes(copied) | FileAttributes.ReadOnly);
        }
        finally
        {
            File.SetAttributes(sourceFile, File.GetAttributes(sourceFile) & ~FileAttributes.ReadOnly);
        }

        Assert.False(Directory.Exists(scratchRoot));
    }

    [Fact]
    public void RefusesToApplyWhenADestinationChangedAfterPlanning()
    {
        using var app = new TempAppFolder();
        app.Write("a.txt", "before");
        app.Write("b.txt", "keep");
        using var workspace = UpgradeWorkspace.Create(app.Root, CancellationToken.None);
        WriteText(workspace, "rule", "App/a.txt", "upgraded-a");
        WriteText(workspace, "rule", "App/b.txt", "upgraded-b");
        WriteText(workspace, "rule", "App/new.txt", "created");
        var candidate = workspace.InspectCandidate(CancellationToken.None);

        // Developer saves b.txt while the upgrade was planning.
        app.Write("b.txt", "developer-edit");
        Assert.Throws<IOException>(() => workspace.Apply(candidate, CancellationToken.None));
        Assert.Equal("before", app.Read("a.txt"));
        Assert.Equal("developer-edit", app.Read("b.txt"));
        Assert.False(File.Exists(Path.Join(app.Root, "App", "new.txt")));

        // Restore b.txt, then create an unexpected file at a planned creation path.
        app.Write("b.txt", "keep");
        app.Write("new.txt", "developer-new");
        Assert.Throws<IOException>(() => workspace.Apply(candidate, CancellationToken.None));
        Assert.Equal("before", app.Read("a.txt"));
        Assert.Equal("developer-new", app.Read("new.txt"));
    }

    [Fact]
    public void ApplyDirectRejectsCaseCollidingTargetsWhenCaseInsensitive()
    {
        using var app = new TempAppFolder();
        var first = WorkspaceEdit.Create(AppPath.Parse("App/new.txt"), [1]);
        var second = WorkspaceEdit.Create(AppPath.Parse("App/NEW.txt"), [2]);

        Assert.Throws<InvalidDataException>(() =>
            UpgradeWorkspace.ApplyDirect(app.Root, [first, second], caseInsensitive: true)
        );
        Assert.False(File.Exists(Path.Join(app.Root, "App", "new.txt")));
        Assert.False(File.Exists(Path.Join(app.Root, "App", "NEW.txt")));

        app.Write("existing.txt", "before");
        var replace = WorkspaceEdit.Replace(
            AppPath.Parse("App/existing.txt"),
            "before"u8.ToArray(),
            "after"u8.ToArray()
        );
        var delete = WorkspaceEdit.Delete(AppPath.Parse("App/EXISTING.txt"), "before"u8.ToArray());

        Assert.Throws<InvalidDataException>(() =>
            UpgradeWorkspace.ApplyDirect(app.Root, [replace, delete], caseInsensitive: true)
        );
        Assert.Equal("before", app.Read("existing.txt"));
    }

    private static void WriteText(UpgradeWorkspace workspace, string owner, string relativePath, string text)
    {
        var path = AppPath.Parse(relativePath);
        var full = UpgradeWorkspace.ResolvePath(workspace.Root, path);
        workspace.ApplyEdits(
            owner,
            [
                new WorkspaceEdit.WriteFile(
                    path,
                    File.Exists(full) ? File.ReadAllBytes(full) : null,
                    Encoding.UTF8.GetBytes(text)
                ),
            ]
        );
    }

    private static void DeleteFile(UpgradeWorkspace workspace, string owner, string relativePath)
    {
        var path = AppPath.Parse(relativePath);
        var full = UpgradeWorkspace.ResolvePath(workspace.Root, path);
        workspace.ApplyEdits(owner, [WorkspaceEdit.Delete(path, File.ReadAllBytes(full))]);
    }
}
