using Altinn.Studio.Cli.Upgrade;
using Altinn.Studio.Cli.Upgrade.v8Tov9;
using Altinn.Studio.StudioctlServer.Studioctl;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Host.Mef;
using Microsoft.CodeAnalysis.Text;

namespace Studioctl.Tests.Upgrade.v8Tov9;

/// <summary>
/// Covers source and target Roslyn/MSBuild hydration on <see cref="UpgradeApp"/> and the v8/v9
/// usability gates in <see cref="CSharpMigrations"/>.
/// </summary>
public sealed class UpgradeAppHydrationTests
{
    private const string V8ProbeSource = """
        namespace Altinn.App.Core.Features { public interface IProcessTaskEnd { } }
        """;

    private static string V9OrderDetailsApi(bool v9) =>
        $$"""
            namespace Altinn.App.Core.Features.Payment
            {
                public interface IOrderDetailsCalculator
                {
                    void CalculateOrderDetails(object instance, string language{{(
                v9 ? ", System.Threading.CancellationToken cancellationToken = default" : ""
            )}});
                }
            }
            """;

    private static readonly string V9Api = V9OrderDetailsApi(v9: true);
    private static readonly MetadataReference V9Reference = SemanticScannerFactory.EmitStubAssembly(
        "Altinn.App.Core",
        V9Api
    );
    private static readonly MetadataReference V8Reference = SemanticScannerFactory.EmitStubAssembly(
        "Altinn.App.Core",
        V9OrderDetailsApi(v9: false)
    );

    private static Compilation Compile(
        bool withRuntime,
        MetadataReference[] extraReferences,
        CSharpParseOptions? parseOptions = null,
        params string[] sources
    ) =>
        CSharpCompilation.Create(
            "Altinn.Application",
            sources.Select(s =>
                CSharpSyntaxTree.ParseText(
                    s,
                    parseOptions ?? CSharpParseOptions.Default,
                    cancellationToken: TestContext.Current.CancellationToken
                )
            ),
            withRuntime ? [.. SemanticScannerFactory.RuntimeReferences, .. extraReferences] : extraReferences,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary)
        );

    [Fact]
    public void ValidateV8Source_GatesMissingApiAndCompileErrors()
    {
        var token = TestContext.Current.CancellationToken;
        Assert.Equal("the project produced no compilation", CSharpMigrations.ValidateV8Source(null, [], null, token));

        var withLoadFailure = CSharpMigrations.ValidateV8Source(
            Compile(false, [], sources: "public class App { }"),
            ["Msbuild failed: The TargetFramework value '' was not recognized"],
            "dotnet restore exited with 1",
            token
        );
        Assert.Contains("Altinn.App v8 API", withLoadFailure, StringComparison.Ordinal);
        Assert.Contains("TargetFramework", withLoadFailure, StringComparison.Ordinal);

        var withRestoreError = CSharpMigrations.ValidateV8Source(
            Compile(false, [], sources: "public class App { }"),
            [],
            "dotnet restore exited with 1: error NU1301: Unable to load the service index",
            token
        );
        Assert.Contains("Altinn.App v8 API", withRestoreError, StringComparison.Ordinal);
        Assert.Contains("NU1301", withRestoreError, StringComparison.Ordinal);

        var withError = CSharpMigrations.ValidateV8Source(
            Compile(false, [], null, V8ProbeSource, "public class Broken { public Missing Field; }"),
            [],
            null,
            token
        );
        Assert.Contains("error(s), first: CS", withError, StringComparison.Ordinal);
    }

    [Fact]
    public void ValidateV8Source_AcceptsUsableAndCSharp14Syntax()
    {
        const string source = """
            public class Counter
            {
                public int Count { get => field; set => field = value < 0 ? 0 : value; }
                public Counter Next { get; set; }
            }
            public static class CounterExtensions
            {
                extension(Counter counter)
                {
                    public int Doubled => counter.Count * 2;
                    public void Reset() => counter.Count = 0;
                }
                public static void ClearNext(Counter counter) => counter?.Next = null;
            }
            """;

        Assert.Null(
            CSharpMigrations.ValidateV8Source(
                Compile(
                    true,
                    [],
                    CSharpParseOptions.Default.WithLanguageVersion(LanguageVersion.CSharp14),
                    V8ProbeSource,
                    source
                ),
                [],
                null,
                TestContext.Current.CancellationToken
            )
        );
    }

    [Fact]
    public async Task HydrateSource_ReportsSemanticStep_FallbackWarning_AndPropagatesCancellation()
    {
        using var app = new TempAppFolder();
        var token = TestContext.Current.CancellationToken;
        var expected = Compile(false, [], sources: V8ProbeSource);

        var okReport = new UpgradeReport();
        var compilation = await app.App.HydrateSource(
            okReport,
            () => Task.FromResult<(Compilation?, string?)>((expected, null)),
            token
        );
        Assert.Same(expected, compilation);
        Assert.Same(expected, app.App.SourceCompilation);
        var finding = Assert.Single(okReport.Findings);
        Assert.Equal("analysis.semantic", finding.Code);
        Assert.Equal(UpgradeFindingKind.Checked, finding.Kind);
        var okMessage = Assert.Single(Assert.Single(okReport.RenderedSteps).Messages);
        Assert.Equal(UpgradeMessageStatus.Ok, okMessage.Status);
        Assert.Contains("exact symbol information", okMessage.Text);

        var unavailableReport = new UpgradeReport();
        Assert.Null(
            await app.App.HydrateSource(
                unavailableReport,
                () => Task.FromResult<(Compilation?, string?)>((null, "the project produced no compilation")),
                token
            )
        );
        Assert.Null(app.App.SourceCompilation);
        var unavailableMsg = Assert.Single(Assert.Single(unavailableReport.RenderedSteps).Messages);
        Assert.Equal(UpgradeMessageStatus.Warning, unavailableMsg.Status);
        Assert.Contains("the project produced no compilation", unavailableMsg.Text);

        var errorReport = new UpgradeReport();
        Assert.Null(
            await app.App.HydrateSource(
                errorReport,
                () => throw new InvalidOperationException("MSBuild could not be located"),
                token
            )
        );
        var errorMsg = Assert.Single(Assert.Single(errorReport.RenderedSteps).Messages);
        Assert.Equal(UpgradeMessageStatus.Warning, errorMsg.Status);
        Assert.Contains("MSBuild could not be located", errorMsg.Text);

        await Assert.ThrowsAsync<OperationCanceledException>(() =>
            app.App.HydrateSource(new UpgradeReport(), () => throw new OperationCanceledException(), token)
        );
    }

    [Fact]
    public void ValidateV9Target_PermitsSourceErrors_AndRejectsMissingOrStaleReferences()
    {
        var token = TestContext.Current.CancellationToken;
        var withSourceError = Compile(true, [V9Reference], sources: "public class App { MissingType Manual; }");
        Assert.Contains(withSourceError.GetDiagnostics(token), d => d.Id == "CS0246");
        Assert.Null(CSharpMigrations.ValidateV9Target(withSourceError, null, token));

        Assert.Equal(
            "dotnet restore exited with 1: NU1301",
            CSharpMigrations.ValidateV9Target(
                Compile(true, [V9Reference], sources: ""),
                "dotnet restore exited with 1: NU1301",
                token
            )
        );
        Assert.Equal(
            "the compilation does not resolve the Altinn.App v9 API",
            CSharpMigrations.ValidateV9Target(Compile(true, [V8Reference], sources: ""), null, token)
        );
        Assert.Equal(
            "the compilation does not resolve the Altinn.App v9 API",
            CSharpMigrations.ValidateV9Target(Compile(true, [], sources: V9Api), null, token)
        );
        Assert.Equal(
            "the target framework references are unavailable",
            CSharpMigrations.ValidateV9Target(Compile(false, [V9Reference], sources: ""), null, token)
        );
    }

    [Fact]
    public void ValidateV9Target_MissingTransitiveReference_RejectsOtherwiseUsableTargetApi()
    {
        var token = TestContext.Current.CancellationToken;
        var dependency = SemanticScannerFactory.EmitStubAssembly("Dependency", "public class Dependency { }");
        var sdk = CSharpCompilation.Create(
            "Altinn.App.Core",
            [
                CSharpSyntaxTree.ParseText(
                    V9Api + "public static class Api { public static void Use(Dependency v) { } }",
                    cancellationToken: token
                ),
            ],
            [.. SemanticScannerFactory.RuntimeReferences, dependency],
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary)
        );
        using var assembly = new MemoryStream();
        Assert.True(sdk.Emit(assembly, cancellationToken: token).Success);
        var compilation = Compile(
            true,
            [MetadataReference.CreateFromImage(assembly.ToArray())],
            sources: "public class App { public void M() { Api.Use(null); } }"
        );

        var problem = CSharpMigrations.ValidateV9Target(compilation, null, token);
        Assert.NotNull(problem);
        Assert.Contains("CS0012", problem, StringComparison.Ordinal);
    }

    [Fact]
    public void UsesConfigurationCondition_DetectsPlainVsConditionedBuildFiles()
    {
        using var app = new TempAppFolder();
        var projectFile = app.Write(
            "App.csproj",
            """<Project Sdk="Microsoft.NET.Sdk.Web"><PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup></Project>"""
        );
        Assert.False(UpgradeApp.UsesConfigurationCondition(app.Root, projectFile));

        var props = Path.Combine(app.Root, "Directory.Build.props");
        File.WriteAllText(
            props,
            """<Project><PropertyGroup Condition="'$(Configuration)' == 'Release'"><DefineConstants>PROD</DefineConstants></PropertyGroup></Project>"""
        );
        Assert.True(UpgradeApp.UsesConfigurationCondition(app.Root, projectFile));

        File.Delete(props);
        Assert.False(UpgradeApp.UsesConfigurationCondition(app.Root, projectFile));

        app.Write("App.csproj", """<Project Sdk="Microsoft.NET.Sdk.Web"><Import Project="Extra.props" /></Project>""");
        Assert.True(UpgradeApp.UsesConfigurationCondition(app.Root, projectFile));
    }

    [Fact]
    public async Task MissingUnusedAssembly_IsReportedByMsbuild_AndPreventsSimplification()
    {
        using var app = new TempAppFolder();
        app.Write("../NuGet.Config", "<configuration><packageSources><clear /></packageSources></configuration>");
        app.Write(
            "../Core/Core.csproj",
            """<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFramework>net10.0</TargetFramework><AssemblyName>Altinn.App.Core</AssemblyName><NuGetAudit>false</NuGetAudit></PropertyGroup></Project>"""
        );
        app.Write("../Core/Api.cs", V9Api);
        app.Write(
            "App.csproj",
            """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup><TargetFramework>net10.0</TargetFramework><NuGetAudit>false</NuGetAudit></PropertyGroup>
              <ItemGroup>
                <ProjectReference Include="../Core/Core.csproj" />
                <Reference Include="Shared"><HintPath>Shared.dll</HintPath></Reference>
              </ItemGroup>
            </Project>
            """
        );
        app.Write("App.cs", "public class App { public global::System.Threading.CancellationToken Token; }");

        var token = TestContext.Current.CancellationToken;
        using var loaded = await app.App.OpenProject("Debug", skipRestore: false, token);
        var compilation = Assert.IsAssignableFrom<Compilation>(await loaded.Project.GetCompilationAsync(token));
        Assert.Null(loaded.RestoreError);
        Assert.Empty(compilation.GetDiagnostics(token).Where(d => d.Severity == DiagnosticSeverity.Error));
        Assert.Null(CSharpMigrations.ValidateV9Target(compilation, null, token));
        Assert.Contains(loaded.LoadFailures, failure => failure.Contains("Shared", StringComparison.Ordinal));

        using var target = await UpgradeApp.HydrateTarget(
            ["Debug"],
            (_, _) => Task.FromResult(loaded),
            CSharpMigrations.ValidateV9Target,
            token
        );
        Assert.Empty(target.Projects);
        Assert.NotNull(target.Problem);
        Assert.StartsWith("Debug: ", target.Problem, StringComparison.Ordinal);
        Assert.Contains("Shared", target.Problem, StringComparison.Ordinal);
    }

    [Fact]
    public async Task UpgradeBuildsDoNotInstallGitHooks_AndCanReuseRestoredAssets()
    {
        using var app = new TempAppFolder();
        app.Write("../NuGet.Config", "<configuration><packageSources><clear /></packageSources></configuration>");
        app.Write(
            "App.csproj",
            """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup><TargetFramework>net10.0</TargetFramework><NuGetAudit>false</NuGetAudit></PropertyGroup>
              <Target Name="InstallHooks" BeforeTargets="Restore;CollectPackageReferences;CoreCompile" Condition="'$(HUSKY)' != '0'">
                <Error Text="Installing hooks requires a Git checkout." />
              </Target>
            </Project>
            """
        );
        app.Write("App.cs", "public class App { }");

        var token = TestContext.Current.CancellationToken;
        var before = Environment.GetEnvironmentVariable("HUSKY");
        using var loaded = await app.App.OpenProject("Debug", skipRestore: false, token);
        Assert.Null(loaded.RestoreError);
        Assert.Empty(loaded.LoadFailures);
        Assert.Equal(before, Environment.GetEnvironmentVariable("HUSKY"));
        Assert.True(app.App.HasRestoredAssets());

        using var reopened = await app.App.OpenProject("Debug", skipRestore: true, token);
        Assert.Null(reopened.RestoreError);
        Assert.Empty(reopened.LoadFailures);
    }

    [Fact]
    public async Task HydrateTarget_ManagesConfigurationWorkspaceLifetimes()
    {
        var token = TestContext.Current.CancellationToken;

        // Both configurations stay alive until AppTarget is disposed.
        using var debug1 = new TrackingWorkspace();
        using var release1 = new TrackingWorkspace();
        var seen = new List<string>();
        using var ok = await UpgradeApp.HydrateTarget(
            ["Debug", "Release"],
            (config, _) =>
            {
                seen.Add(config);
                return Task.FromResult(CreateLoaded(config == "Debug" ? debug1 : release1, V9Reference));
            },
            CSharpMigrations.ValidateV9Target,
            token
        );
        Assert.Equal(["Debug", "Release"], seen);
        Assert.Equal(2, ok.Projects.Count);
        Assert.Null(ok.Problem);
        Assert.False(debug1.IsDisposed);
        Assert.False(release1.IsDisposed);
        ok.Dispose();
        Assert.True(debug1.IsDisposed);
        Assert.True(release1.IsDisposed);

        // Unusable Release disposes both Debug and Release.
        using var debug2 = new TrackingWorkspace();
        using var release2 = new TrackingWorkspace();
        using var badRelease = await UpgradeApp.HydrateTarget(
            ["Debug", "Release"],
            (config, _) =>
                Task.FromResult(
                    CreateLoaded(config == "Debug" ? debug2 : release2, config == "Debug" ? V9Reference : V8Reference)
                ),
            CSharpMigrations.ValidateV9Target,
            token
        );
        Assert.Empty(badRelease.Projects);
        Assert.Equal("Release: the compilation does not resolve the Altinn.App v9 API", badRelease.Problem);
        Assert.True(debug2.IsDisposed);
        Assert.True(release2.IsDisposed);

        // Interrupted Release disposes Debug and propagates only cancellation.
        foreach (var canceled in new[] { false, true })
        {
            using var debug3 = new TrackingWorkspace();
            Task<LoadedProject> Open(string config, CancellationToken _)
            {
                if (config == "Debug")
                    return Task.FromResult(CreateLoaded(debug3, V9Reference));
                throw canceled
                    ? new OperationCanceledException()
                    : new InvalidOperationException("MSBuild unavailable");
            }

            if (canceled)
            {
                await Assert.ThrowsAsync<OperationCanceledException>(() =>
                    UpgradeApp.HydrateTarget(["Debug", "Release"], Open, CSharpMigrations.ValidateV9Target, token)
                );
            }
            else
            {
                using var failed = await UpgradeApp.HydrateTarget(
                    ["Debug", "Release"],
                    Open,
                    CSharpMigrations.ValidateV9Target,
                    token
                );
                Assert.Empty(failed.Projects);
                Assert.Contains("MSBuild unavailable", failed.Problem, StringComparison.Ordinal);
            }
            Assert.True(debug3.IsDisposed);
        }
    }

    private static LoadedProject CreateLoaded(Workspace workspace, MetadataReference reference)
    {
        var id = ProjectId.CreateNewId();
        var project =
            workspace
                .CurrentSolution.AddProject(id, "App", "App", LanguageNames.CSharp)
                .WithProjectCompilationOptions(id, new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary))
                .WithProjectMetadataReferences(id, [.. SemanticScannerFactory.RuntimeReferences, reference])
                .AddDocument(DocumentId.CreateNewId(id), "App.cs", SourceText.From("public class App { }"))
                .GetProject(id)
            ?? throw new InvalidOperationException("Fixture project unavailable");
        return new LoadedProject(project, [], null);
    }

    private sealed class TrackingWorkspace() : Workspace(MefHostServices.DefaultHost, "Test")
    {
        public bool IsDisposed { get; private set; }

        protected override void Dispose(bool finalize)
        {
            IsDisposed = true;
            base.Dispose(finalize);
        }
    }
}
