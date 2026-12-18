using Altinn.Studio.Cli.Upgrade;
using Altinn.Studio.Common.AppTesting;
using Altinn.Studio.Common.Domain.App;

namespace Studioctl.Tests.Upgrade;

public sealed class CheckoutTests
{
    private static FileWrite Write(AppSnapshot app, string path, string text) =>
        new(
            AppPath.Parse(path),
            app.Find(AppPath.Parse(path))?.Content ?? throw new InvalidOperationException($"No {path}."),
            new AppFileContent(Altinn.Studio.Common.Domain.TextContent.From(text))
        );

    [Fact]
    public void VersionControlBuildOutputAndEditorStateAreNotPartOfTheApp()
    {
        using var app = new AppFolder(
            TestApp
                .MinimalV8()
                .WithFile("App/bin/Debug/App.dll", "built")
                .WithFile("App/obj/project.assets.json", "{}")
                .WithFile("App/ui/bin/layouts/Page.json", "{}")
                .WithFile(".vs/state.json", "{}")
        );
        app.Write(".git/HEAD", "ref: refs/heads/main");

        var snapshot = new Checkout(app.Root).Read(TestContext.Current.CancellationToken);

        Assert.Equal(
            ["App/App.csproj", "App/Program.cs", "App/ui/bin/layouts/Page.json", "Dockerfile"],
            snapshot.Paths.Select(path => path.Value)
        );
    }

    [Fact]
    public void AFileIsReadWhenItIsFirstAskedFor()
    {
        using var app = new AppFolder(Names.App("a.json"));
        var snapshot = new Checkout(app.Root).Read(TestContext.Current.CancellationToken);

        app.Write("a.json", "later");

        var content =
            snapshot.Find(AppPath.Parse("a.json"))?.Content ?? throw new InvalidOperationException("No file.");
        Assert.Equal("later"u8, content.Bytes.Span);
    }

    [Fact]
    public void AReplacedFileKeepsItsPermissions()
    {
        if (OperatingSystem.IsWindows())
            return;
        using var app = new AppFolder(Names.App("run.sh"));
        const UnixFileMode mode = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
        File.SetUnixFileMode(app.PathOf("run.sh"), mode);
        var checkout = new Checkout(app.Root);
        var snapshot = checkout.Read(TestContext.Current.CancellationToken);

        checkout.Apply([Write(snapshot, "run.sh", "new")], null, TestContext.Current.CancellationToken);

        Assert.Equal("new", app.Text("run.sh"));
        Assert.Equal(mode, File.GetUnixFileMode(app.PathOf("run.sh")));
        Assert.Equal(["run.sh"], Directory.EnumerateFiles(app.Root).Select(Path.GetFileName));
    }

    [Fact]
    public void NothingIsWrittenWhenOneFileCannotBeReplaced()
    {
        using var app = new AppFolder(Names.App("a.json", "b.json"));
        var checkout = new Checkout(app.Root);
        var snapshot = checkout.Read(TestContext.Current.CancellationToken);
        FileWrite[] writes = [Write(snapshot, "a.json", "new a"), Write(snapshot, "b.json", "new b")];
        File.SetAttributes(app.PathOf("b.json"), FileAttributes.ReadOnly);

        Assert.Throws<UnauthorizedAccessException>(() =>
            checkout.Apply(writes, null, TestContext.Current.CancellationToken)
        );

        Assert.Equal(Names.None, app.Text("a.json"));
    }

    [Fact]
    public void AFileIsNotWrittenThroughALink()
    {
        using var app = new AppFolder(Names.App("real/a.json"));
        var checkout = new Checkout(app.Root);
        var write = new FileWrite(
            AppPath.Parse("linked/a.json"),
            new AppFileContent(() => File.ReadAllBytes(app.PathOf("real/a.json"))),
            new AppFileContent(Altinn.Studio.Common.Domain.TextContent.From("new"))
        );
        Directory.CreateSymbolicLink(app.PathOf("linked"), app.PathOf("real"));

        Assert.Throws<IOException>(() => checkout.Apply([write], null, TestContext.Current.CancellationToken));

        Assert.Equal(Names.None, app.Text("real/a.json"));
    }

    [Fact]
    public void CancellingStopsBeforeTheFirstFileIsWrittenAndNotBetweenFiles()
    {
        using var app = new AppFolder(Names.App("a.json", "b.json"));
        var checkout = new Checkout(app.Root);
        var snapshot = checkout.Read(TestContext.Current.CancellationToken);
        FileWrite[] writes = [Write(snapshot, "a.json", "new a"), Write(snapshot, "b.json", "new b")];

        using var before = new CancellationTokenSource();
        before.Cancel();
        Assert.Throws<OperationCanceledException>(() => checkout.Apply(writes, null, before.Token));
        Assert.Equal(Names.None, app.Text("a.json"));
        Assert.Equal(Names.None, app.Text("b.json"));

        // Cancelled while the first file is written: the app is not left with some of the changes.
        using var between = new CancellationTokenSource();
        checkout.Apply(writes, _ => between.Cancel(), between.Token);
        Assert.Equal("new a", app.Text("a.json"));
        Assert.Equal("new b", app.Text("b.json"));
    }

    [Fact]
    public void NothingIsWrittenWhenAnAncestorOfADestinationIsAFile()
    {
        using var app = new AppFolder(Names.App("a.json").WithFile("App/Properties", "ordinary file"));
        var checkout = new Checkout(app.Root);
        var snapshot = checkout.Read(TestContext.Current.CancellationToken);
        FileWrite[] writes =
        [
            Write(snapshot, "a.json", "new a"),
            new FileWrite(
                AppPath.Parse("App/Properties/launchSettings.json"),
                null,
                new AppFileContent(Altinn.Studio.Common.Domain.TextContent.From("{}"))
            ),
        ];

        var error = Assert.Throws<IOException>(() =>
            checkout.Apply(writes, null, TestContext.Current.CancellationToken)
        );

        Assert.Contains("App/Properties", error.Message, StringComparison.Ordinal);
        Assert.Equal(Names.None, app.Text("a.json"));
        Assert.Equal("ordinary file", app.Text("App/Properties"));
    }

    [Fact]
    public void AFileChangedDuringApplyingIsNotOverwritten()
    {
        using var app = new AppFolder(Names.App("a.json", "b.json"));
        var checkout = new Checkout(app.Root);
        var snapshot = checkout.Read(TestContext.Current.CancellationToken);
        FileWrite[] writes = [Write(snapshot, "a.json", "new a"), Write(snapshot, "b.json", "new b")];

        var error = Assert.Throws<IOException>(() =>
            checkout.Apply(
                writes,
                applied =>
                {
                    if (applied.Value == "a.json")
                        app.Write("b.json", "editor save");
                },
                TestContext.Current.CancellationToken
            )
        );

        Assert.Contains("b.json", error.Message, StringComparison.Ordinal);
        Assert.Equal("editor save", app.Text("b.json"));
    }

    [Fact]
    public void DeletionIsReportedBeforeCleaningUpTheEmptyFolder()
    {
        using var app = new AppFolder(Names.App("folder/last.json"));
        var checkout = new Checkout(app.Root);
        var token = TestContext.Current.CancellationToken;
        var path = AppPath.Parse("folder/last.json");
        var file = checkout.Read(token).Find(path) ?? throw new InvalidOperationException("No file.");
        var applied = new List<AppPath>();

        checkout.Apply(
            [new FileWrite(path, file.Content, null)],
            deleted =>
            {
                Assert.False(File.Exists(app.PathOf(deleted.Value)));
                Assert.True(Directory.Exists(app.PathOf("folder")));
                applied.Add(deleted);
            },
            token
        );

        Assert.Equal([path], applied);
        Assert.False(Directory.Exists(app.PathOf("folder")));
    }

    [Fact]
    public void AFileChangedDuringApplyingIsNotDeleted()
    {
        using var app = new AppFolder(Names.App("a.json", "b.json"));
        var checkout = new Checkout(app.Root);
        var snapshot = checkout.Read(TestContext.Current.CancellationToken);
        FileWrite[] writes =
        [
            Write(snapshot, "a.json", "new a"),
            new FileWrite(
                AppPath.Parse("b.json"),
                snapshot.Find(AppPath.Parse("b.json"))?.Content ?? throw new InvalidOperationException("No b.json."),
                null
            ),
        ];

        var error = Assert.Throws<IOException>(() =>
            checkout.Apply(
                writes,
                applied =>
                {
                    if (applied.Value == "a.json")
                        app.Write("b.json", "editor save");
                },
                TestContext.Current.CancellationToken
            )
        );

        Assert.Contains("b.json", error.Message, StringComparison.Ordinal);
        Assert.Equal("editor save", app.Text("b.json"));
    }
}
