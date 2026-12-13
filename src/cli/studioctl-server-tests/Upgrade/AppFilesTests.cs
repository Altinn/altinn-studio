using Altinn.Studio.Cli.Upgrade;
using Altinn.Studio.Cli.Upgrade.v8Tov9;
using Altinn.Studio.Common.AppTesting;
using Altinn.Studio.Common.Domain.App;
using Studioctl.Tests.Upgrade.v8Tov9;

namespace Studioctl.Tests.Upgrade;

public sealed class AppFilesTests
{
    [Fact]
    public async Task AnAppNeverBorrowsDocumentsFromItsParentRepository()
    {
        using var app = new TempAppFolder();
        var files = TestApp
            .MinimalV8()
            .WithFile(AppPaths.ProjectRelative(AppPaths.Metadata), TaskBindingApps.Legacy.ReadBytes(AppPaths.Metadata))
            .WithFile(AppPaths.ProjectRelative(AppPaths.Process), "unrelated")
            .WithFile(AppPaths.ProjectRelative(AppPaths.Policy), "unrelated")
            .WithFile(AppPaths.ProjectRelative(AppPaths.Texts) + "/resource.nb.json", "unrelated")
            .WithFile(AppPaths.ProjectRelative(AppPaths.LayoutSets), "unrelated");
        app.WriteRepository(files);
        var token = TestContext.Current.CancellationToken;

        var bindings = app.Files.ReadBindings();
        Assert.Null(bindings.Metadata);
        Assert.Null(bindings.Process);
        Assert.Null(await app.Files.ReadMetadata(token));
        Assert.Null(AppFiles.Find(app.Root, AppPaths.Policy));
        Assert.Null(AppTextResources.ResolveTextsDirectory(app.Root));
        Assert.Null(new TaskUiSettings(app.Files).UiFolder);

        var report = new UpgradeReport();
        using var workspace = UpgradeWorkspace.Create(app.Root, token);
        var result = await OfflineUpgrade.Run(workspace, report, token);
        Assert.True(result is UpgradeOutcome.Completed or UpgradeOutcome.Manual);
        Assert.DoesNotContain(report.Findings, finding => finding.RuleId == "app.dataTypeTaskIds");
        Assert.DoesNotContain(
            workspace.InspectCandidate(token).Changes,
            change => change.Path == AppPaths.ProjectRelative(AppPaths.Metadata) || change.Path == AppPaths.Metadata
        );
    }

    [Fact]
    public async Task BindingsAndEditsShareOneParseUntilTheBytesChange()
    {
        using var app = new TempAppFolder();
        var token = TestContext.Current.CancellationToken;
        var path = AppPaths.ProjectRelative(AppPaths.Metadata);
        const string source = """{"dataTypes":[{"id":"first","taskId":"A"}]}""";
        var file = app.Write(path, source);
        var before = Assert.IsType<MetadataRevision>(await app.Files.ReadMetadata(token));
        var bindings = app.Files.ReadBindings();
        Assert.Same(before.Path, bindings.Metadata);
        Assert.Same(before, await app.Files.ReadMetadata(token));
        Assert.Null(bindings.CheckDefaultDataType(null, "first"));

        // Neither size nor timestamp can identify a revision.
        var timestamp = File.GetLastWriteTimeUtc(file);
        app.Write(path, source.Replace("first", "other", StringComparison.Ordinal));
        File.SetLastWriteTimeUtc(file, timestamp);
        var after = app.Files.ReadBindings();
        var current = Assert.IsType<MetadataRevision>(await app.Files.ReadMetadata(token));
        Assert.Same(current.Path, after.Metadata);
        Assert.NotSame(before, current);
        Assert.Equal(V9UiBindingIssue.UndeclaredDataType, after.CheckDefaultDataType(null, "first"));
        Assert.Null(after.CheckDefaultDataType(null, "other"));
        Assert.Null(bindings.CheckDefaultDataType(null, "first"));
        var result = DataTypeTaskIdsMigration.Plan(current);
        Assert.Equal(Path.GetFullPath(file), Path.GetFullPath(Assert.Single(result.Edits).Path));
        var location = Assert.Single(Assert.Single(result.Findings).Evidence);
        Assert.Equal(current.Path.Value, location.Path);
        Assert.Equal("other", location.Symbol);

        File.Delete(file);
        Assert.Null(await app.Files.ReadMetadata(token));
        Assert.Null(app.Files.ReadBindings().Metadata);
        app.WriteBytes(path, [0xFF]);
        Assert.Equal(
            V9UiBindingIssue.MetadataUnavailable,
            app.Files.ReadBindings().CheckDefaultDataType(null, "other")
        );
    }

    [Fact]
    public async Task ReadCreatesRevisionCheckedReplaceAndDeleteEdits()
    {
        using var app = new TempAppFolder();
        var token = TestContext.Current.CancellationToken;
        Assert.Null(await app.App.Read(AppPaths.Dockerfile, token));

        app.Write("../Dockerfile", "FROM mcr.microsoft.com/dotnet/sdk:8.0\n");
        var file = Assert.IsType<AppFile>(await app.App.Read(AppPaths.Dockerfile, token));
        Assert.Equal(AppPaths.Dockerfile, file.RelativePath);
        Assert.Equal("FROM mcr.microsoft.com/dotnet/sdk:8.0\n", file.Text);
        Assert.Equal(new UpgradeEvidence(AppPaths.Dockerfile, 1, "FROM"), file.Evidence(1, "FROM"));

        var replace = file.Replace("FROM mcr.microsoft.com/dotnet/sdk:11.0\n");
        var stale = file.Replace("FROM mcr.microsoft.com/dotnet/sdk:9.0\n");
        FileInstallation.ApplyAll([replace]);
        Assert.Equal("FROM mcr.microsoft.com/dotnet/sdk:11.0\n", app.Read("../Dockerfile"));
        Assert.Throws<IOException>(() => FileInstallation.ApplyAll([stale]));

        var updated = Assert.IsType<AppFile>(await app.App.Read(AppPaths.Dockerfile, token));
        FileInstallation.ApplyAll([updated.Delete()]);
        Assert.Null(await app.App.Read(AppPaths.Dockerfile, token));

        FileInstallation.ApplyAll([app.App.Create(AppPaths.Dockerfile, "FROM scratch\n")]);
        Assert.Equal("FROM scratch\n", (await app.App.Read(AppPaths.Dockerfile, token))?.Text);
    }

    [Fact]
    public void UpgradeAppWrapsDomainDescriptionFilesAndCSharpHandle()
    {
        using var folder = new TempAppFolder();
        folder.WriteRepository(TestApp.MinimalV8());
        var token = TestContext.Current.CancellationToken;
        using var workspace = UpgradeWorkspace.Create(folder.Root, token);

        var fromWorkspace = UpgradeApp.From(workspace);
        Assert.Same(workspace.Source.Description, fromWorkspace.Description);
        Assert.Equal(Path.Combine(workspace.Root, AppPaths.Project), fromWorkspace.ProjectFile);
        Assert.NotNull(fromWorkspace.CSharp);

        var standalone = UpgradeApp.Open(folder.Root);
        Assert.IsType<ProjectDescription.WellFormed>(standalone.Description.AppProject);
    }
}
