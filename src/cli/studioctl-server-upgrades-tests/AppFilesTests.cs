using Altinn.Studio.Common.AppTesting;
using Altinn.Studio.Common.Domain.App;
using Altinn.Studio.StudioctlServer.Upgrades.Migrations.v8Tov9;
using Altinn.Studio.StudioctlServer.Upgrades.Tests.v8Tov9;

namespace Altinn.Studio.StudioctlServer.Upgrades.Tests;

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
        Assert.Null(new TaskUiSettings(app.Root).UiFolder);

        var report = new UpgradeReport();
        using var workspace = UpgradeWorkspace.Create(app.Root, token);
        var result = await OfflineUpgrade.Run(workspace.Root, report, TextWriter.Null, workspace.Journal, token);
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
        Assert.Equal(TaskBindingIssue.UndeclaredDataType, after.CheckDefaultDataType(null, "first"));
        Assert.Null(after.CheckDefaultDataType(null, "other"));
        Assert.Null(bindings.CheckDefaultDataType(null, "first"));
        var result = DataTypeTaskIdsMigration.Plan(current);
        Assert.Equal(Path.GetFullPath(file), Path.GetFullPath(Assert.Single(result.Edits).Path));
        var location = Assert.Single(Assert.Single(result.Findings).Evidence);
        Assert.Equal(current.Path.Value, location.Path);
        Assert.Equal("other", location.Binding?.DataTypeId);

        File.Delete(file);
        Assert.Null(await app.Files.ReadMetadata(token));
        Assert.Null(app.Files.ReadBindings().Metadata);
        app.WriteBytes(path, [0xFF]);
        Assert.Equal(
            TaskBindingIssue.MetadataUnavailable,
            app.Files.ReadBindings().CheckDefaultDataType(null, "other")
        );
    }
}
