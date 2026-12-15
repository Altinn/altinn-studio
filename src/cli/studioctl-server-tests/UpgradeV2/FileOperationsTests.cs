using Altinn.Studio.Cli.UpgradeV2;
using Altinn.Studio.Common.AppTesting;
using Altinn.Studio.Common.Domain;
using Altinn.Studio.Common.Domain.App;

namespace Studioctl.Tests.UpgradeV2;

/// <summary>A migration creates, deletes and moves files of the kinds it declared to edit.</summary>
public sealed class FileOperationsTests
{
    private static readonly AppFileSet<FormsApplicationMetadataDocument> _lists = new(
        "lists/*.json",
        FormsApplicationMetadataDocument.TryParse
    );
    private static readonly TextContent _none = TextContent.From(Names.None);

    private static TestMigration Migration(
        string id,
        Action<MigrationRun, FileSetEdit<FormsApplicationMetadataDocument>> run
    ) =>
        new(
            id,
            migration =>
            {
                var lists = migration.Edits(_lists);
                migration.Runs(migrationRun => run(migrationRun, lists));
            }
        );

    private static OpenFile<FormsApplicationMetadataDocument>? At(
        MigrationRun run,
        FileSetEdit<FormsApplicationMetadataDocument> lists,
        string path
    ) => run.Open(lists).FirstOrDefault(file => file.Path.Value == path);

    // Creates the file unless the app has it, so that doing it again changes nothing.
    private static TestMigration Creates(string id, string path) =>
        Migration(
            id,
            (run, lists) =>
            {
                if (At(run, lists, path) is null)
                    Names.Add(run.Create(lists, AppPath.Parse(path), _none), id);
            }
        );

    [Fact]
    public async Task ACreatedFileHasWhatWritersWroteIntoItAndIsThereForLaterMigrations()
    {
        var seen = new List<string>();
        var reads = Migration("reads", (run, lists) => seen.AddRange(run.Open(lists).Select(file => file.Path.Value)));

        var run = await UpgradeRun.Of(Names.App("lists/a.json"), Creates("creates", "lists/new.json"), reads);

        Assert.Equal(["creates"], Names.In(run, "lists/new.json"));
        Assert.Equal(["lists/new.json"], run.Step("creates").ChangedFiles.Select(path => path.Value));
        Assert.Equal(["lists/a.json", "lists/new.json"], seen[..2]);
    }

    [Fact]
    public async Task ADeletedFileIsGoneForLaterMigrations()
    {
        var deletes = Migration(
            "deletes",
            (run, lists) =>
            {
                if (At(run, lists, "lists/a.json") is { } file)
                    run.Delete(file);
            }
        );
        var seen = new List<string>();
        var reads = Migration("reads", (run, lists) => seen.AddRange(run.Open(lists).Select(file => file.Path.Value)));

        var run = await UpgradeRun.Of(Names.App("lists/a.json", "lists/b.json"), deletes, reads);

        Assert.Null(run.Result.Find(AppPath.Parse("lists/a.json")));
        Assert.Equal(["lists/b.json"], seen.Distinct());
        Assert.Equal(["lists/a.json"], run.Step("deletes").ChangedFiles.Select(path => path.Value));
    }

    [Fact]
    public async Task AMovedFileTakesWhatWritersWroteIntoItAlong()
    {
        var moves = Migration(
            "moves",
            (run, lists) =>
            {
                if (At(run, lists, "lists/old.json") is not { } file)
                    return;
                Names.Add(file, "edited");
                run.Move(file, AppPath.Parse("lists/new.json"));
            }
        );

        var run = await UpgradeRun.Of(Names.App("lists/old.json", "lists/other.json"), moves);

        Assert.Null(run.Result.Find(AppPath.Parse("lists/old.json")));
        Assert.Equal(["edited"], Names.In(run, "lists/new.json"));
        Assert.Equal(["lists/old.json", "lists/new.json"], run.Step("moves").ChangedFiles.Select(path => path.Value));
    }

    [Fact]
    public async Task AFileMovedWithoutBeingChangedKeepsItsContent()
    {
        var app = Names.App("lists/old.json");
        var before = UpgradeRun.Snapshot(app).Find(AppPath.Parse("lists/old.json"))?.Content.Hash;
        var moves = Migration(
            "moves",
            (run, lists) =>
            {
                if (At(run, lists, "lists/old.json") is { } file)
                    run.Move(file, AppPath.Parse("lists/new.json"));
            }
        );

        var run = await UpgradeRun.Of(app, moves);

        Assert.Equal(before, run.Result.Find(AppPath.Parse("lists/new.json"))?.Content.Hash);
    }

    private static readonly Dictionary<
        string,
        Action<MigrationRun, FileSetEdit<FormsApplicationMetadataDocument>>
    > _refused = new()
    {
        ["a file where the app has one"] = (run, lists) => run.Create(lists, AppPath.Parse("lists/a.json"), _none),
        ["a file outside the set"] = (run, lists) => run.Create(lists, AppPath.Parse("other/a.json"), _none),
        ["a file that is not of the kind"] = (run, lists) =>
            run.Create(lists, AppPath.Parse("lists/b.json"), TextContent.From("[]")),
        ["two files at one path"] = (run, lists) =>
        {
            run.Create(lists, AppPath.Parse("lists/b.json"), _none);
            run.Create(lists, AppPath.Parse("lists/b.json"), _none);
        },
        ["a move onto a file"] = (run, lists) => run.Move(run.Open(lists)[0], AppPath.Parse("lists/a.json")),
        ["a move out of the set"] = (run, lists) => run.Move(run.Open(lists)[0], AppPath.Parse("other/a.json")),
    };

    public static TheoryData<string> Refused => [.. _refused.Keys];

    [Theory]
    [MemberData(nameof(Refused))]
    public async Task WhatWouldLoseAFileOrLeaveTheDeclaredKindIsRefused(string what)
    {
        var run = await UpgradeRun.Of(Names.App("lists/a.json"), Migration(what, _refused[what]));

        Assert.Equal(StepStatus.Failed, run.Step(what).Status);
        Assert.Equal(["lists/a.json"], run.Result.Paths.Select(path => path.Value));
    }

    [Fact]
    public async Task APlanCreatesAndDeletesFilesAndTheFoldersTheyNeedOrLeaveEmpty()
    {
        using var app = new AppFolder(Names.App("lists/a.json", "keep/b.json"));
        Directory.CreateDirectory(app.PathOf("empty"));
        var moves = new TestMigration(
            "moves",
            migration =>
            {
                var all = migration.Edits(Names.FileSet("**/*.json"));
                migration.Runs(run =>
                {
                    if (run.Open(all).FirstOrDefault(file => file.Path.Value == "lists/a.json") is { } file)
                        run.Move(file, AppPath.Parse("deep/er/a.json"));
                });
            }
        );

        var plan = await new UpgradeEngine().Plan(
            new UpgradeRequest(app.Root, new TestUpgrade(moves)),
            null,
            TestContext.Current.CancellationToken
        );
        Assert.Equal(
            [
                new FileChange(AppPath.Parse("deep/er/a.json"), FileOperation.Create, ["moves"]),
                new FileChange(AppPath.Parse("lists/a.json"), FileOperation.Delete, ["moves"]),
            ],
            plan.Changes
        );
        Assert.True(File.Exists(app.PathOf("lists/a.json")));
        plan.Apply(token: TestContext.Current.CancellationToken);

        Assert.Equal(Names.None, app.Text("deep/er/a.json"));
        Assert.False(Directory.Exists(app.PathOf("lists")));
        Assert.True(Directory.Exists(app.PathOf("empty")));
        Assert.True(File.Exists(app.PathOf("keep/b.json")));
    }

    [Fact]
    public async Task APlanIsNotAppliedWhenAFileHasAppearedWhereItCreatesOne()
    {
        using var app = new AppFolder(Names.App("lists/a.json"));
        var plan = await new UpgradeEngine().Plan(
            new UpgradeRequest(app.Root, new TestUpgrade(Creates("creates", "lists/new.json"))),
            null,
            TestContext.Current.CancellationToken
        );
        app.Write("lists/new.json", "mine");

        Assert.Throws<IOException>(() => plan.Apply(token: TestContext.Current.CancellationToken));

        Assert.Equal("mine", app.Text("lists/new.json"));
    }
}
