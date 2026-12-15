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

/// <summary>A migration moves, deletes, copies and replaces files it does not look into.</summary>
public sealed class RawFilesTests
{
    private static readonly RawFiles _folder = new("ui/**");
    private static readonly byte[] _notText = [0xFF, 0x00, 0xC3];

    private static TestMigration Migration(string id, Action<MigrationRun, RawEdit> run) =>
        new(
            id,
            migration =>
            {
                var files = migration.Edits(_folder);
                migration.Runs(migrationRun => run(migrationRun, files));
            }
        );

    private static byte[] Bytes(UpgradeRun run, string path) =>
        run.Result.Find(AppPath.Parse(path))?.Content.Bytes.ToArray() ?? [];

    [Fact]
    public async Task EveryFileOfAFolderMovesAsItIsWhateverItIs()
    {
        var moves = Migration(
            "moves",
            (run, files) =>
            {
                foreach (
                    var file in run.Open(files)
                        .Where(file => file.Path.Value.StartsWith("ui/form/", StringComparison.Ordinal))
                )
                    run.Move(file, AppPath.Parse("ui/Task_1/" + file.Path.Value["ui/form/".Length..]));
            }
        );
        var app = TestApp
            .Empty()
            .WithFile("ui/form/layouts/Start.json", "{ not json")
            .WithFile("ui/form/logo.bin", _notText)
            .WithFile("ui/other/kept.txt", "kept");

        var run = await UpgradeRun.Of(app, moves);

        Assert.Equal(
            ["ui/Task_1/layouts/Start.json", "ui/Task_1/logo.bin", "ui/other/kept.txt"],
            run.Result.Paths.Select(path => path.Value)
        );
        Assert.Equal(_notText, Bytes(run, "ui/Task_1/logo.bin"));
        Assert.Equal("{ not json", run.Text("ui/Task_1/layouts/Start.json"));
    }

    [Fact]
    public async Task AFileIsCopiedDeletedAndGivenOtherBytes()
    {
        var changes = Migration(
            "changes",
            (run, files) =>
            {
                var open = run.Open(files);
                if (open.FirstOrDefault(file => file.Path.Value == "ui/old.bin") is { } old)
                {
                    run.Create(files, AppPath.Parse("ui/copy.bin"), old.Bytes);
                    run.Delete(old);
                }
                if (open.FirstOrDefault(file => file.Path.Value == "ui/kept.bin") is { } kept)
                    kept.Replace(new byte[] { 1, 2, 3 });
            }
        );
        var read = new List<string>();
        var reads = new TestMigration(
            "reads",
            migration =>
            {
                var files = migration.Reads(_folder);
                migration.Runs(run =>
                    read.AddRange(run.Read(files).Select(file => $"{file.Path}:{file.Bytes.Length}"))
                );
            }
        );
        var app = TestApp.Empty().WithFile("ui/old.bin", _notText).WithFile("ui/kept.bin", _notText);

        var run = await UpgradeRun.Of(app, changes, reads);

        Assert.Equal(["ui/copy.bin", "ui/kept.bin"], run.Result.Paths.Select(path => path.Value));
        Assert.Equal(_notText, Bytes(run, "ui/copy.bin"));
        Assert.Equal(new byte[] { 1, 2, 3 }, Bytes(run, "ui/kept.bin"));
        Assert.Equal(["ui/copy.bin:3", "ui/kept.bin:3"], read.Distinct());
        Assert.Equal(
            ["ui/copy.bin", "ui/kept.bin", "ui/old.bin"],
            run.Step("changes").ChangedFiles.Select(path => path.Value).Order()
        );
    }

    [Fact]
    public void AMigrationThatEditsRawFilesWaitsForAndIsWaitedForByThoseThatUseTheSameFilesAsDocuments()
    {
        var pages = new AppFileSet<FormsApplicationMetadataDocument>(
            "ui/*/layouts/*.json",
            FormsApplicationMetadataDocument.TryParse
        );
        TestMigration Pages(string id) =>
            new(
                id,
                migration =>
                {
                    migration.Edits(pages);
                    migration.Runs(_ => { });
                }
            );

        var graph = MigrationGraph.Build([Pages("before"), Migration("moves", (_, _) => { }), Pages("after")]);

        Assert.Equal([0], graph.WaitsFor(1).Select(wait => wait.Migration));
        Assert.Equal([0, 1], graph.WaitsFor(2).Select(wait => wait.Migration));
    }
}
