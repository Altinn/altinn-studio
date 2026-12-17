using Altinn.Studio.Cli.Upgrade;
using Altinn.Studio.Common.AppTesting;
using Altinn.Studio.Common.Domain;
using Altinn.Studio.Common.Domain.App;

namespace Studioctl.Tests.Upgrade;

/// <summary>
/// The private folder of an upgrade has the files of the snapshot a tool works on, and keeps what tools leave beside
/// them.
/// </summary>
public sealed class ToolFolderTests
{
    private static readonly AppPath _a = AppPath.Parse("App/a.txt");
    private static readonly AppPath _b = AppPath.Parse("App/sub/b.txt");

    private static AppSnapshot App(params (AppPath Path, string Text)[] files) =>
        AppSnapshot.Create(
            files.Select(file => KeyValuePair.Create(file.Path, new AppFileContent(TextContent.From(file.Text))))
        );

    // What the folder has, by path from the folder.
    private static Task<Dictionary<string, string>> Files(ToolFolder toolFolder, AppSnapshot app) =>
        toolFolder.Use(
            app,
            folder =>
                Task.FromResult(
                    Directory
                        .EnumerateFiles(folder.Path, "*", SearchOption.AllDirectories)
                        .ToDictionary(
                            file => Path.GetRelativePath(folder.Path, file).Replace(Path.DirectorySeparatorChar, '/'),
                            File.ReadAllText
                        )
                ),
            TestContext.Current.CancellationToken
        );

    [Fact]
    public async Task TheFolderHasTheFilesOfTheSnapshotAToolWorksOn()
    {
        using var toolFolder = new ToolFolder();
        var first = App((_a, "a"), (_b, "b"));

        Assert.Equal(new() { ["App/a.txt"] = "a", ["App/sub/b.txt"] = "b" }, await Files(toolFolder, first));

        var content = new AppFileContent(TextContent.From("changed"));
        Assert.Equal(new() { ["App/a.txt"] = "changed" }, await Files(toolFolder, first.With(_a, content).Without(_b)));
    }

    [Fact]
    public async Task WhatAToolLeavesBesideTheAppStaysAndWhatItDoesToTheAppsFilesDoesNot()
    {
        using var toolFolder = new ToolFolder();
        var app = App((_a, "a"));
        await toolFolder.Use(
            app,
            async folder =>
            {
                await File.WriteAllTextAsync(folder.File(_a), "overwritten", TestContext.Current.CancellationToken);
                Directory.CreateDirectory(Path.Combine(folder.Path, "App", "obj"));
                await File.WriteAllTextAsync(
                    Path.Combine(folder.Path, "App", "obj", "built.txt"),
                    "built",
                    TestContext.Current.CancellationToken
                );
                return true;
            },
            TestContext.Current.CancellationToken
        );

        Assert.Equal(new() { ["App/a.txt"] = "a", ["App/obj/built.txt"] = "built" }, await Files(toolFolder, app));
    }

    [Fact]
    public async Task ATemporaryReplacementCannotPassForTheSnapshotEvenWithTheSameSizeAndTimestamp()
    {
        using var toolFolder = new ToolFolder();
        var app = App((_a, "a"));
        await toolFolder.Use(
            app,
            folder =>
            {
                var file = folder.File(_a);
                var before = File.GetLastWriteTimeUtc(file);
                folder.Replace(_a, TextContent.From("b"));
                File.SetLastWriteTimeUtc(file, before);
                Assert.Equal("b", File.ReadAllText(file));
                Assert.Throws<InvalidOperationException>(() => folder.Replace(_b, TextContent.From("new")));
                return Task.FromResult(true);
            },
            TestContext.Current.CancellationToken
        );

        Assert.Equal(new() { ["App/a.txt"] = "a" }, await Files(toolFolder, app));
    }

    [Fact]
    public async Task AFolderKnowsWhichOfItsFilesAreTheApps()
    {
        using var toolFolder = new ToolFolder();

        var (app, tool) = await toolFolder.Use(
            App((_a, "a")),
            folder =>
                Task.FromResult(
                    (
                        folder.AppFile(folder.File(_a)),
                        folder.AppFile(Path.Combine(folder.Path, "App", "obj", "built.txt"))
                    )
                ),
            TestContext.Current.CancellationToken
        );

        Assert.Equal(_a, app);
        Assert.Null(tool);
    }

    [Fact]
    public async Task TheFolderIsGoneWhenTheUpgradeIsOver()
    {
        string path;
        using (var toolFolder = new ToolFolder())
        {
            path = await toolFolder.Use(
                App((_a, "a")),
                folder => Task.FromResult(folder.Path),
                TestContext.Current.CancellationToken
            );
            Assert.True(Directory.Exists(path));
        }

        Assert.False(Directory.Exists(path));
    }

    [Fact]
    public async Task IsolatedToolsSeeTheWholeSnapshotAndDoNotChangeTheSharedCopy()
    {
        using var tools = new ToolFolder();
        var app = App((_a, "feature flag"), (_b, "imported file"));
        var token = TestContext.Current.CancellationToken;
        await tools.Use(
            app,
            async shared =>
            {
                await tools.UseIsolated(
                    app,
                    isolated =>
                    {
                        Assert.Equal("feature flag", File.ReadAllText(isolated.File(_a)));
                        Assert.Equal("imported file", File.ReadAllText(isolated.File(_b)));
                        isolated.Replace(_a, TextContent.From("changed"));
                        Assert.Equal("changed", File.ReadAllText(isolated.File(_a)));
                        return Task.FromResult(true);
                    },
                    token
                );
                Assert.Equal("feature flag", await File.ReadAllTextAsync(shared.File(_a), token));
                return true;
            },
            token
        );
    }
}
