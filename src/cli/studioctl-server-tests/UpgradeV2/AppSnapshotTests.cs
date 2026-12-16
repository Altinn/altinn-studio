using Altinn.Studio.Cli.UpgradeV2;
using Altinn.Studio.Cli.UpgradeV2.Forms;
using Altinn.Studio.Cli.UpgradeV2.V8ToV9;
using Altinn.Studio.Common.AppTesting;
using Altinn.Studio.Common.Domain;
using Altinn.Studio.Common.Domain.App;

namespace Studioctl.Tests.UpgradeV2;

public sealed class AppSnapshotTests
{
    private static AppSnapshot Snapshot(bool ignoreCase, params (string Path, string Text)[] files) =>
        AppSnapshot.Create(
            files.Select(file =>
                KeyValuePair.Create(AppPath.Parse(file.Path), new AppFileContent(TextContent.From(file.Text)))
            ),
            ignoreCase
        );

    [Fact]
    public void AChangeGivesTheNextSnapshotAndLeavesThisOne()
    {
        var first = Snapshot(ignoreCase: false, ("a.json", "one"), ("b.json", "two"));
        var a = AppPath.Parse("a.json");
        var b = AppPath.Parse("b.json");

        var next = first.With(a, new AppFileContent(TextContent.From("changed")));

        Assert.Equal("one"u8.ToArray(), first.Find(a)?.Content.Bytes.ToArray());
        Assert.Equal("changed"u8.ToArray(), next.Find(a)?.Content.Bytes.ToArray());
        Assert.Same(first.Find(b)?.Content, next.Find(b)?.Content);
        Assert.Null(first.Find(AppPath.Parse("c.json")));
    }

    [Fact]
    public void AFileThatDidNotChangeKeepsItsDocument()
    {
        var first = UpgradeRun.Snapshot(TaskBindingApps.Legacy);
        var metadata = AppPath.Parse(AppPaths.Metadata);
        var document = first.Find(metadata)?.Content.Open(FormsAppFiles.Metadata);

        var next = first.With(AppPath.Parse(AppPaths.Program), new AppFileContent(TextContent.From("changed")));

        Assert.IsType<FormsApplicationMetadataDocument>(document);
        Assert.Same(document, next.Find(metadata)?.Content.Open(FormsAppFiles.Metadata));
    }

    [Fact]
    public void WhereTheFileSystemIgnoresCaseAFileKeepsThePathTheAppSpells()
    {
        var spelled = AppPath.Parse("App/config/ApplicationMetadata.json");
        var asked = AppPath.Parse(AppPaths.Metadata);
        var ignoring = Snapshot(ignoreCase: true, (spelled.Value, "{}"));

        Assert.Equal(spelled, ignoring.Find(asked)?.Path);
        Assert.Equal(spelled, ignoring.With(asked, new AppFileContent(TextContent.From("[]"))).Find(asked)?.Path);
        Assert.Null(Snapshot(ignoreCase: false, (spelled.Value, "{}")).Find(asked));
    }

    [Fact]
    public async Task AMigrationReportsTheFileByThePathTheAppSpells()
    {
        const string spelled = "App/config/ApplicationMetadata.json";
        var app = Snapshot(ignoreCase: true, (spelled, """{"dataTypes":[{"id":"model","taskId":"Task_1"}]}"""));
        var report = new Report();

        using var toolFolder = new ToolFolder();
        await new Scheduler(
            MigrationGraph.Build([new DataTypeTaskIds()]),
            app,
            toolFolder,
            report,
            TestContext.Current.CancellationToken
        ).Run();

        var step = Assert.Single(report.Steps);
        Assert.Equal([AppPath.Parse(spelled)], step.ChangedFiles);
        Assert.Contains(spelled, Assert.Single(step.Findings).Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ASnapshotDescribesItsApp()
    {
        var description = UpgradeRun.Snapshot(TestApp.MinimalV8()).Description;

        Assert.IsType<AppDescription.FormsApp.LibraryV8OrEarlier>(description);
        Assert.Equal("net8.0", description.TargetFramework);
    }
}
