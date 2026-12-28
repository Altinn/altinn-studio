using System.Collections.Concurrent;
using System.Net;
using Altinn.Studio.Cli.Upgrade;
using Altinn.Studio.Cli.Upgrade.V8ToV9;
using Altinn.Studio.Common.AppTesting;
using Altinn.Studio.Common.Domain.App;
using NuGet.Versioning;

namespace Studioctl.Tests.Upgrade;

public sealed class PackageSourcesTests
{
    private const string Source = "https://packages.test/v3/index.json";

    private const string ServiceIndex = """
        {"resources":[
          {"@id":"https://packages.test/old/","@type":"RegistrationsBaseUrl"},
          {"@id":"https://packages.test/registration/","@type":"RegistrationsBaseUrl/3.6.0"}
        ]}
        """;

    // A source answers from what it is given for each address, and that nothing is there for any other.
    private sealed class FakeSource(
        Dictionary<string, string> documents,
        Func<string, Task<HttpResponseMessage>>? respond = null
    ) : HttpMessageHandler
    {
        public ConcurrentQueue<string> Asked { get; } = new();

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken
        )
        {
            var address = request.RequestUri?.AbsoluteUri ?? "";
            Asked.Enqueue(address);
            if (documents.TryGetValue(address, out var document))
                return Task.FromResult(
                    new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(document) }
                );
            return respond?.Invoke(address) ?? Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        }
    }

    private static string Leaf(string version, string needs = "", bool listed = true) =>
        "{\"catalogEntry\":{\"version\":\""
        + version
        + "\",\"listed\":"
        + (listed ? "true" : "false")
        + ",\"dependencyGroups\":["
        + needs
        + "]}}";

    private static string Needs(string framework, string id, string range) =>
        "{\"targetFramework\":\""
        + framework
        + "\",\"dependencies\":[{\"id\":\""
        + id
        + "\",\"range\":\""
        + range
        + "\"}]}";

    [Fact]
    public async Task AnUnlistedInstalledVersionMovesToTheFirstListedBuildForV9()
    {
        var source = new FakeSource(
            new()
            {
                [Source] = ServiceIndex,
                ["https://packages.test/registration/example/index.json"] = $$"""
                {"items":[{"items":[
                  {{Leaf("1.0.0", Needs("net8.0", "Altinn.App.Core", "8.0.0"), listed: false)}},
                  {{Leaf("2.0.0", Needs("net11.0", "Altinn.App.Core", "9.0.0"), listed: false)}},
                  {{Leaf("2.0.1", Needs("net11.0", "Altinn.App.Core", "9.0.0"))}}
                ]}]}
                """,
                ["https://packages.test/registration/altinn.app.api/index.json"] = $$"""
                {"items":[{"items":[{{Leaf("9.0.0")}},{{Leaf("9.1.0", listed: false)}}]}]}
                """,
            }
        );
        using var http = new HttpMessageInvoker(source);
        var sources = new PackageSources([Source], http);
        var (example, _) = await sources.Read("Example", CancellationToken.None);
        var (api, _) = await sources.Read("Altinn.App.Api", CancellationToken.None);
        Assert.NotNull(example);
        Assert.NotNull(api);
        var packages = new PublishedPackages([example, api, Package("Altinn.App.Core", ["9.0.0", "9.1.0"])]);
        Assert.Equal("9.0.0", V9Packages.Target(packages)?.ToString());
        var app = TestApp
            .Empty()
            .WithFile(
                AppPaths.Project,
                """<Project><ItemGroup><PackageReference Include="Example" Version="1.0.0" /></ItemGroup></Project>"""
            );

        var run = await UpgradeRun.Of(UpgradeRun.Snapshot(app).WithPackages(packages), new PackagesForV9());

        Assert.Equal("project.packageForV9", Assert.Single(run.Findings).Code);
        Assert.Contains("2.0.1", run.Text(AppPaths.Project));
    }

    [Fact]
    public async Task APackageIsReadWithItsVersionsLowestFirstAndWhatEachNeeds()
    {
        var source = new FakeSource(
            new()
            {
                [Source] = ServiceIndex,
                ["https://packages.test/registration/some.package/index.json"] = $$"""
                {"items":[{"items":[
                  {{Leaf("9.0.0-preview.1", Needs("net11.0", "Altinn.App.Core", "[9.0.0-preview.10, )"))}},
                  {{Leaf("8.0.1", Needs("net8.0", "Altinn.App.Core", "[8.0.0, )"))}},
                  {{Leaf("8.0.0", listed: false)}}
                ]}]}
                """,
            }
        );
        using var http = new HttpMessageInvoker(source);

        var (package, unread) = await new PackageSources([Source], http).Read("Some.Package", CancellationToken.None);

        Assert.Empty(unread);
        Assert.NotNull(package);
        Assert.Equal(
            ["8.0.0", "8.0.1", "9.0.0-preview.1"],
            package.Versions.Select(version => version.Version.ToString())
        );
        Assert.False(package.Versions[0].Listed);
        var built = Assert.Single(package.Versions[2].Needs);
        Assert.Equal("net11.0", built.Framework);
        Assert.Equal([VersionRange.Parse("[9.0.0-preview.10, )")], package.Versions[2].Accepts("altinn.app.core"));
        Assert.Empty(package.Versions[2].Accepts("Another.Package"));
    }

    [Fact]
    public async Task APackageWithManyVersionsIsReadFromItsPages()
    {
        var source = new FakeSource(
            new()
            {
                [Source] = ServiceIndex,
                ["https://packages.test/registration/some.package/index.json"] =
                    """{"items":[{"@id":"https://packages.test/registration/some.package/page/1.json"}]}""",
                ["https://packages.test/registration/some.package/page/1.json"] = $$"""{"items":[{{Leaf("1.0.0")}}]}""",
            }
        );
        using var http = new HttpMessageInvoker(source);

        var (package, _) = await new PackageSources([Source], http).Read("Some.Package", CancellationToken.None);

        Assert.Equal(["1.0.0"], package?.Versions.Select(version => version.Version.ToString()));
    }

    [Fact]
    public async Task APackageNoSourceHasIsNotKnownAndASourceThatCannotBeReadIsNamed()
    {
        var source = new FakeSource(new() { [Source] = ServiceIndex });
        using var http = new HttpMessageInvoker(source);
        var sources = new PackageSources([Source, "/a/folder", "https://down.test/v3/index.json"], http);

        var (package, unread) = await sources.Read("Some.Package", CancellationToken.None);
        await sources.Read("Other.Package", CancellationToken.None);

        Assert.Null(package);
        Assert.Equal(2, unread.Count);
        Assert.StartsWith("/a/folder: ", unread[0], StringComparison.Ordinal);
        Assert.StartsWith("https://down.test/v3/index.json: ", unread[1], StringComparison.Ordinal);
        // What a source says about where its packages are is asked for once.
        Assert.Single(source.Asked, address => address == Source);
    }

    [Fact]
    public async Task ASourceThatReturnsJsonOfUnexpectedShapeIsUnreadAndRemainingSourcesAreAsked()
    {
        const string badIndex = "https://bad.test/v3/index.json";
        const string badItems = "https://bad-items.test/v3/index.json";
        var source = new FakeSource(
            new()
            {
                [badIndex] = """{"resources":null}""",
                [badItems] =
                    """{"resources":[{"@id":"https://bad-items.test/reg/","@type":"RegistrationsBaseUrl/3.6.0"}]}""",
                ["https://bad-items.test/reg/altinn.app.core/index.json"] = """{"items":null}""",
                [Source] = ServiceIndex,
                ["https://packages.test/registration/altinn.app.core/index.json"] =
                    $$"""{"items":[{"items":[{{Leaf("9.0.0")}}]}]}""",
            }
        );
        using var http = new HttpMessageInvoker(source);
        var sources = new PackageSources([badIndex, badItems, Source], http);

        var (package, unread) = await sources.Read("Altinn.App.Core", CancellationToken.None);

        Assert.NotNull(package);
        Assert.Equal(["9.0.0"], package.Versions.Select(version => version.Version.ToString()));
        Assert.Equal(2, unread.Count);
        Assert.StartsWith($"{badIndex}: ", unread[0], StringComparison.Ordinal);
        Assert.StartsWith($"{badItems}: ", unread[1], StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(
        new[] { "9.0.0-preview.18", "9.0.0-preview.19" },
        new[] { "9.0.0-preview.18", "9.0.0-preview.19" },
        "9.0.0-preview.19"
    )]
    [InlineData(new[] { "9.0.0", "9.1.0-preview.1" }, new[] { "9.0.0", "9.1.0-preview.1" }, "9.0.0")]
    [InlineData(new[] { "9.0.0-preview.19" }, new[] { "9.0.0-preview.18" }, null)]
    [InlineData(new[] { "8.9.0", "9.0.0-preview.17", "10.0.0" }, new[] { "8.9.0", "9.0.0-preview.17", "10.0.0" }, null)]
    public void TheVersionToMoveToIsTheNewestOfV9ThatBothPackagesHaveAReleaseFirst(
        string[] api,
        string[] core,
        string? expected
    )
    {
        var packages = new PublishedPackages([Package("Altinn.App.Api", api), Package("Altinn.App.Core", core)]);

        Assert.Equal(expected, V9Packages.Target(packages)?.ToString());
    }

    [Fact]
    public void ThereIsNoVersionToMoveToWhenAPackageOfTheAppLibraryIsNotKnown()
    {
        var packages = new PublishedPackages([Package("Altinn.App.Api", ["9.0.0"])]);

        Assert.Null(V9Packages.Target(packages));
    }

    [Fact]
    public async Task PackageSourcesAreReadFromTheProjectsFolder()
    {
        var app = TestApp
            .Empty()
            .WithFile("NuGet.Config", "<configuration><packageSources><clear/></packageSources></configuration>")
            .WithFile(
                "App/NuGet.Config",
                """<configuration><packageSources><clear/><add key="app" value="local-feed"/></packageSources></configuration>"""
            )
            .WithFile(
                AppPaths.Project,
                """<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup></Project>"""
            );
        var uses = new TestMigration(
            "uses",
            migration =>
            {
                migration.Needs(V9Packages.Value);
                migration.Runs(_ => { });
            }
        );

        var run = await UpgradeRun.Of(app, uses);

        var step = run.Step(V9Packages.Id);
        Assert.Contains(step.Findings, finding => finding.Message.Contains("local-feed", StringComparison.Ordinal));
    }

    [Fact]
    public async Task DotnetListsPackageSourcesFromTheProjectsFolderAndFallsBackToRootWhenMissing()
    {
        const string projectUrl = "https://only.test/v3/index.json";
        const string rootUrl = "https://root.test/v3/index.json";
        var token = TestContext.Current.CancellationToken;
        using var tools = new ToolFolder();

        var withProjectConfig = UpgradeRun.Snapshot(
            TestApp
                .Empty()
                .WithFile("NuGet.Config", "<configuration><packageSources><clear/></packageSources></configuration>")
                .WithFile(
                    "App/NuGet.Config",
                    $"""<configuration><packageSources><clear/><add key="app" value="{projectUrl}"/></packageSources></configuration>"""
                )
                .WithFile(
                    AppPaths.Project,
                    """<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup></Project>"""
                )
        );
        var sources = await tools.Use(
            withProjectConfig,
            folder => Dotnet.PackageSources(folder, AppPath.Parse(AppPaths.Project), token),
            token
        );
        Assert.Equal([projectUrl], sources);

        var withoutProjectFolder = UpgradeRun.Snapshot(
            TestApp
                .Empty()
                .WithFile(
                    "NuGet.Config",
                    $"""<configuration><packageSources><clear/><add key="root" value="{rootUrl}"/></packageSources></configuration>"""
                )
        );
        using var rootTools = new ToolFolder();
        var fallbackSources = await rootTools.Use(
            withoutProjectFolder,
            folder => Dotnet.PackageSources(folder, AppPath.Parse(AppPaths.Project), token),
            token
        );
        Assert.Equal([rootUrl], fallbackSources);
    }

    [Fact]
    public async Task AllPagesAreReadRegardlessOfMissingMalformedOrOldBounds()
    {
        var source = new FakeSource(
            new()
            {
                [Source] = ServiceIndex,
                ["https://packages.test/registration/altinn.app.api/index.json"] = """
                {"items":[
                  {"@id":"https://packages.test/old","lower":"1.0.0","upper":"8.9.9"},
                  {"@id":"https://packages.test/missing"},
                  {"@id":"https://packages.test/bad","lower":"bad","upper":"not-a-version"},
                  {"@id":"https://packages.test/types","lower":2,"upper":{}}
                ]}
                """,
                ["https://packages.test/old"] = $$"""{"items":[{{Leaf("8.0.0")}}]}""",
                ["https://packages.test/missing"] = $$"""{"items":[{{Leaf("9.0.0")}}]}""",
                ["https://packages.test/bad"] = $$"""{"items":[{{Leaf("9.1.0")}}]}""",
                ["https://packages.test/types"] = $$"""{"items":[{{Leaf("9.2.0")}}]}""",
            }
        );
        using var http = new HttpMessageInvoker(source);

        var (package, unread) = await new PackageSources([Source], http).Read(
            "Altinn.App.Api",
            TestContext.Current.CancellationToken
        );

        Assert.Empty(unread);
        Assert.NotNull(package);
        Assert.Equal(
            ["8.0.0", "9.0.0", "9.1.0", "9.2.0"],
            package.Versions.Select(version => version.Version.ToString())
        );
    }

    [Theory]
    [InlineData("""{"items":[{"items":[]}]}""")]
    [InlineData("""{"items":[{"items":[{"catalogEntry":{"version":"bad"}}]}]}""")]
    public async Task ARegistrationWithoutValidVersionsDoesNotIdentifyAPackage(string index)
    {
        var source = new FakeSource(
            new() { [Source] = ServiceIndex, ["https://packages.test/registration/example/index.json"] = index }
        );
        using var http = new HttpMessageInvoker(source);

        var (package, unread) = await new PackageSources([Source], http).Read(
            "Example",
            TestContext.Current.CancellationToken
        );

        Assert.Null(package);
        Assert.Empty(unread);
    }

    [Fact]
    public async Task AFailedOldPageDiscardsTheEntireSourceAndKeepsOtherSources()
    {
        const string broken = "https://broken.test/v3/index.json";
        var source = new FakeSource(
            new()
            {
                [broken] =
                    """{"resources":[{"@id":"https://broken.test/reg/","@type":"RegistrationsBaseUrl/3.6.0"}]}""",
                ["https://broken.test/reg/altinn.app.api/index.json"] = $$"""
                {"items":[
                  {"@id":"https://broken.test/old","lower":"1.0.0","upper":"8.9.9"},
                  {"items":[{{Leaf("9.1.0")}}]},
                  {"@id":"https://broken.test/new","lower":"9.2.0","upper":"9.3.0"}
                ]}
                """,
                ["https://broken.test/new"] = $$"""{"items":[{{Leaf("9.2.0")}}]}""",
                [Source] = ServiceIndex,
                ["https://packages.test/registration/altinn.app.api/index.json"] =
                    $$"""{"items":[{"items":[{{Leaf("9.0.0")}}]}]}""",
            }
        );
        using var http = new HttpMessageInvoker(source);

        var (package, unread) = await new PackageSources([broken, Source], http).Read(
            "Altinn.App.Api",
            TestContext.Current.CancellationToken
        );

        Assert.NotNull(package);
        Assert.Equal(["9.0.0"], package.Versions.Select(version => version.Version.ToString()));
        Assert.Equal($"{broken}: https://broken.test/old is not there.", Assert.Single(unread));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ParallelPageFailuresReportTheFirstInIndexOrderUnlessCanceled(bool cancel)
    {
        var token = TestContext.Current.CancellationToken;
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(token);
        var first = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        var second = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var source = new FakeSource(
            new()
            {
                [Source] = ServiceIndex,
                ["https://packages.test/registration/example/index.json"] = """
                {"items":[{"@id":"https://packages.test/first"},{"@id":"https://packages.test/second"}]}
                """,
            },
            address =>
            {
                if (address == "https://packages.test/first")
                    return first.Task;
                if (address == "https://packages.test/second")
                    second.SetResult();
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
            }
        );
        using var http = new HttpMessageInvoker(source);
        var reading = new PackageSources([Source], http).Read("Example", cancellation.Token);
        await second.Task.WaitAsync(TimeSpan.FromSeconds(10), token);
        if (cancel)
            await cancellation.CancelAsync();
        first.SetException(new HttpRequestException("first failed"));

        if (cancel)
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => reading);
        else
        {
            var (package, unread) = await reading;
            Assert.Null(package);
            Assert.Equal($"{Source}: first failed", Assert.Single(unread));
        }
    }

    [Fact]
    public async Task PagesAndPackageIndexesWaitForAConnectionBeforeStartingTheirHttpTimeout()
    {
        var token = TestContext.Current.CancellationToken;
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var pages = Enumerable.Range(1, 17).Select(i => $$"""{"@id":"https://packages.test/page/{{i}}"}""");
        var source = new FakeSource(
            new()
            {
                [Source] = ServiceIndex,
                ["https://packages.test/registration/example/index.json"] =
                    $$"""{"items":[{{string.Join(",", pages)}}]}""",
            },
            async _ =>
            {
                await release.Task.WaitAsync(token);
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("""{"items":[]}""") };
            }
        );
        using var http = new HttpMessageInvoker(source);
        var sources = new PackageSources([Source], http);
        var reading = sources.Read("Example", token);
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(token);
        var queued = sources.Read("Another", cancellation.Token);
        await cancellation.CancelAsync();
        var started = source.Asked.ToArray();
        release.SetResult();

        Assert.Equal(16, started.Count(address => address.Contains("/page/", StringComparison.Ordinal)));
        Assert.DoesNotContain("https://packages.test/registration/another/index.json", started);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => queued);
        Assert.Empty((await reading).Unread);
        Assert.Contains("https://packages.test/page/17", source.Asked);
    }

    [Fact]
    public async Task ANewDiscoveryReadsTheServiceIndexAgain()
    {
        var documents = new Dictionary<string, string>
        {
            [Source] = ServiceIndex,
            ["https://packages.test/registration/example/index.json"] =
                $$"""{"items":[{"items":[{{Leaf("1.0.0")}}]}]}""",
            ["https://packages.test/new/example/index.json"] = $$"""{"items":[{"items":[{{Leaf("2.0.0")}}]}]}""",
        };
        using var http = new HttpMessageInvoker(new FakeSource(documents));
        var token = TestContext.Current.CancellationToken;
        var (before, _) = await new PackageSources([Source], http).Read("Example", token);
        documents[Source] =
            """{"resources":[{"@id":"https://packages.test/new/","@type":"RegistrationsBaseUrl/3.6.0"}]}""";

        var (after, _) = await new PackageSources([Source], http).Read("Example", token);

        Assert.NotNull(before);
        Assert.NotNull(after);
        Assert.Equal("1.0.0", Assert.Single(before.Versions).Version.ToString());
        Assert.Equal("2.0.0", Assert.Single(after.Versions).Version.ToString());
    }

    private static PublishedPackage Package(string id, string[] versions) =>
        new(id, [.. versions.Select(version => new PublishedVersion(NuGetVersion.Parse(version), []))]);
}
