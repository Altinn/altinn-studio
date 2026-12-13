using Altinn.Studio.Cli.Upgrade;
using Altinn.Studio.Cli.Upgrade.v8Tov9;
using Altinn.Studio.StudioctlServer.Studioctl;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Host.Mef;
using Microsoft.CodeAnalysis.Text;

namespace Studioctl.Tests.Upgrade.v8Tov9;

/// <summary>
/// Covers both hydration phases of <see cref="AppCSharp"/> and the v8/v9 usability gates in
/// <see cref="CSharpMigrations"/>: source validation and reporting, target validation and workspace
/// lifecycle, configuration detection, and skipping redundant restores.
/// </summary>
public sealed class AppCSharpTests
{
    private const string V8ProbeSource = """
        namespace Altinn.App.Core.Features
        {
            public interface IProcessTaskEnd { }
        }
        """;

    private static string V9OrderDetailsApi(bool v9)
    {
        var token = v9 ? ", System.Threading.CancellationToken cancellationToken = default" : "";
        return $$"""
            namespace Altinn.App.Core.Features.Payment
            {
                public interface IOrderDetailsCalculator
                {
                    void CalculateOrderDetails(object instance, string language{{token}});
                }
            }
            """;
    }

    private static readonly string V9Api = V9OrderDetailsApi(v9: true);

    private static readonly MetadataReference[] RuntimeReferences =
    [
        .. (
            AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES") as string
            ?? throw new InvalidOperationException("TRUSTED_PLATFORM_ASSEMBLIES not available")
        )
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .Select(static path => (MetadataReference)MetadataReference.CreateFromFile(path)),
    ];

    private static readonly MetadataReference V9Reference = SemanticScannerFactory.EmitStubAssembly(
        "Altinn.App.Core",
        V9Api
    );

    private static readonly MetadataReference V8Reference = SemanticScannerFactory.EmitStubAssembly(
        "Altinn.App.Core",
        V9OrderDetailsApi(v9: false)
    );

    private static Compilation CompileWithoutReferences(params string[] sources) =>
        CSharpCompilation.Create(
            "Altinn.Application",
            sources.Select(static source => CSharpSyntaxTree.ParseText(source)),
            references: null,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary)
        );

    private static Compilation CompileWithRuntime(
        CSharpParseOptions parseOptions,
        MetadataReference[] extraReferences,
        params string[] sources
    ) =>
        CSharpCompilation.Create(
            "Altinn.Application",
            sources.Select(source =>
                CSharpSyntaxTree.ParseText(
                    source,
                    parseOptions,
                    cancellationToken: TestContext.Current.CancellationToken
                )
            ),
            [.. RuntimeReferences, .. extraReferences],
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary)
        );

    [Fact]
    public void ValidateV8Source_NullCompilation_FallsBack()
    {
        var problem = CSharpMigrations.ValidateV8Source(null, [], null, TestContext.Current.CancellationToken);

        Assert.Equal("the project produced no compilation", problem);
    }

    [Fact]
    public void ValidateV8Source_MissingProbeType_ReportsLoadFailureOrRestoreError()
    {
        var withLoadFailure = CSharpMigrations.ValidateV8Source(
            CompileWithoutReferences("public class App { }"),
            ["Msbuild failed: The TargetFramework value '' was not recognized"],
            "dotnet restore exited with 1",
            TestContext.Current.CancellationToken
        );

        Assert.NotNull(withLoadFailure);
        Assert.Contains("Altinn.App v8 API", withLoadFailure, StringComparison.Ordinal);
        Assert.Contains("TargetFramework", withLoadFailure, StringComparison.Ordinal);

        var withRestoreError = CSharpMigrations.ValidateV8Source(
            CompileWithoutReferences("public class App { }"),
            [],
            "dotnet restore exited with 1: error NU1301: Unable to load the service index",
            TestContext.Current.CancellationToken
        );

        Assert.NotNull(withRestoreError);
        Assert.Contains("Altinn.App v8 API", withRestoreError, StringComparison.Ordinal);
        Assert.Contains("NU1301", withRestoreError, StringComparison.Ordinal);
    }

    [Fact]
    public void ValidateV8Source_CompileErrors_FallBack_NamingTheFirstError()
    {
        var problem = CSharpMigrations.ValidateV8Source(
            CompileWithoutReferences(V8ProbeSource, "public class Broken { public Missing Field; }"),
            [],
            null,
            TestContext.Current.CancellationToken
        );

        Assert.NotNull(problem);
        Assert.Contains("error(s), first: CS", problem, StringComparison.Ordinal);
    }

    [Fact]
    public void ValidateV8Source_UsableAndCSharp14Syntax_Succeeds()
    {
        const string source = """
            public class Counter
            {
                public int Count
                {
                    get => field;
                    set => field = value < 0 ? 0 : value;
                }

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

        var problem = CSharpMigrations.ValidateV8Source(
            CompileWithRuntime(
                CSharpParseOptions.Default.WithLanguageVersion(LanguageVersion.CSharp14),
                [],
                V8ProbeSource,
                source
            ),
            [],
            null,
            TestContext.Current.CancellationToken
        );

        Assert.Null(problem);
    }

    [Fact]
    public async Task HydrateSource_ReportsUsableCompilation_AsOkOnItsOwnStep()
    {
        using var app = new TempAppFolder();
        var report = new UpgradeReport();
        var expected = CompileWithoutReferences(V8ProbeSource);

        var compilation = await app.App.CSharp.HydrateSource(
            report,
            () => Task.FromResult<(Compilation?, string?)>((expected, null)),
            TestContext.Current.CancellationToken
        );

        Assert.Same(expected, compilation);
        Assert.Same(expected, app.App.CSharp.SourceCompilation);
        Assert.Null(app.App.CSharp.SourceProblem);
        var finding = Assert.Single(report.Findings);
        Assert.Equal("analysis.semantic", finding.Code);
        Assert.Equal(UpgradeFindingKind.Checked, finding.Kind);
        var step = Assert.Single(report.RenderedSteps);
        Assert.Equal("Semantic analysis", step.Name);
        var message = Assert.Single(step.Messages);
        Assert.Equal(UpgradeMessageStatus.Ok, message.Status);
        Assert.Contains("exact symbol information", message.Text);
    }

    [Fact]
    public async Task HydrateSource_ReportsUnavailableAndFailure_AsWarningInsteadOfThrowing()
    {
        using var app = new TempAppFolder();
        var unavailableReport = new UpgradeReport();

        var unavailable = await app.App.CSharp.HydrateSource(
            unavailableReport,
            () => Task.FromResult<(Compilation?, string?)>((null, "the project produced no compilation")),
            TestContext.Current.CancellationToken
        );

        Assert.Null(unavailable);
        Assert.Null(app.App.CSharp.SourceCompilation);
        var unavailableMessage = Assert.Single(Assert.Single(unavailableReport.RenderedSteps).Messages);
        Assert.Equal(UpgradeMessageStatus.Warning, unavailableMessage.Status);
        Assert.Contains("falling back to syntax-based detection", unavailableMessage.Text);
        Assert.Contains("the project produced no compilation", unavailableMessage.Text);

        var errorReport = new UpgradeReport();
        var failed = await app.App.CSharp.HydrateSource(
            errorReport,
            () => throw new InvalidOperationException("MSBuild could not be located"),
            TestContext.Current.CancellationToken
        );

        Assert.Null(failed);
        Assert.Equal("MSBuild could not be located", app.App.CSharp.SourceProblem);
        var errorMessage = Assert.Single(Assert.Single(errorReport.RenderedSteps).Messages);
        Assert.Equal(UpgradeMessageStatus.Warning, errorMessage.Status);
        Assert.Contains("MSBuild could not be located", errorMessage.Text);
    }

    [Fact]
    public async Task HydrateSource_PropagatesCancellation()
    {
        using var app = new TempAppFolder();
        var report = new UpgradeReport();

        await Assert.ThrowsAsync<OperationCanceledException>(() =>
            app.App.CSharp.HydrateSource(
                report,
                () => throw new OperationCanceledException(),
                TestContext.Current.CancellationToken
            )
        );
    }

    [Fact]
    public void ValidateV9Target_PermitsUnrelatedSourceErrors_AndRejectsMissingOrStaleReferences()
    {
        var token = TestContext.Current.CancellationToken;
        var withSourceError = CompileWithRuntime(
            CSharpParseOptions.Default,
            [V9Reference],
            "public class App { MissingType ManualMigration; }"
        );
        Assert.Contains(withSourceError.GetDiagnostics(token), diagnostic => diagnostic.Id == "CS0246");
        Assert.Null(CSharpMigrations.ValidateV9Target(withSourceError, null, token));

        Assert.Equal(
            "dotnet restore exited with 1: NU1301",
            CSharpMigrations.ValidateV9Target(
                CompileWithRuntime(CSharpParseOptions.Default, [V9Reference], ""),
                "dotnet restore exited with 1: NU1301",
                token
            )
        );
        Assert.Equal(
            "the compilation does not resolve the Altinn.App v9 API",
            CSharpMigrations.ValidateV9Target(
                CompileWithRuntime(CSharpParseOptions.Default, [V8Reference], ""),
                null,
                token
            )
        );
        Assert.Equal(
            "the compilation does not resolve the Altinn.App v9 API",
            CSharpMigrations.ValidateV9Target(CompileWithRuntime(CSharpParseOptions.Default, [], V9Api), null, token)
        );
        Assert.Equal(
            "the target framework references are unavailable",
            CSharpMigrations.ValidateV9Target(CSharpCompilation.Create("App", references: [V9Reference]), null, token)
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
                    V9Api + "public static class Api { public static void Use(Dependency value) { } }",
                    cancellationToken: token
                ),
            ],
            [.. RuntimeReferences, dependency],
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary)
        );
        using var assembly = new MemoryStream();
        Assert.True(sdk.Emit(assembly, cancellationToken: token).Success);
        var compilation = CompileWithRuntime(
            CSharpParseOptions.Default,
            [MetadataReference.CreateFromImage(assembly.ToArray())],
            "public class App { public void M() { Api.Use(null); } }"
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
            """
            <Project Sdk="Microsoft.NET.Sdk.Web">
              <PropertyGroup>
                <TargetFramework>net10.0</TargetFramework>
              </PropertyGroup>
            </Project>
            """
        );
        Assert.False(AppCSharp.UsesConfigurationCondition(app.Root, projectFile));

        var props = Path.Combine(app.Root, "Directory.Build.props");
        File.WriteAllText(
            props,
            """
            <Project>
              <PropertyGroup Condition="'$(Configuration)' == 'Release'">
                <DefineConstants>PROD</DefineConstants>
              </PropertyGroup>
            </Project>
            """
        );
        Assert.True(AppCSharp.UsesConfigurationCondition(app.Root, projectFile));

        File.Delete(props);
        Assert.False(AppCSharp.UsesConfigurationCondition(app.Root, projectFile));

        app.Write(
            "App.csproj",
            """
            <Project Sdk="Microsoft.NET.Sdk.Web">
              <Import Project="Extra.props" />
            </Project>
            """
        );
        Assert.True(AppCSharp.UsesConfigurationCondition(app.Root, projectFile));
    }

    [Fact]
    public async Task MissingUnusedAssembly_IsReportedByMsbuild_AndPreventsSimplification()
    {
        using var app = new TempAppFolder();
        app.Write("../NuGet.Config", "<configuration><packageSources><clear /></packageSources></configuration>");
        app.Write(
            "../Core/Core.csproj",
            """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <TargetFramework>net10.0</TargetFramework>
                <AssemblyName>Altinn.App.Core</AssemblyName>
                <NuGetAudit>false</NuGetAudit>
              </PropertyGroup>
            </Project>
            """
        );
        app.Write("../Core/Api.cs", V9Api);
        app.Write(
            "App.csproj",
            """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <TargetFramework>net10.0</TargetFramework>
                <NuGetAudit>false</NuGetAudit>
              </PropertyGroup>
              <ItemGroup>
                <ProjectReference Include="../Core/Core.csproj" />
                <Reference Include="Shared"><HintPath>Shared.dll</HintPath></Reference>
              </ItemGroup>
            </Project>
            """
        );
        app.Write("App.cs", "public class App { public global::System.Threading.CancellationToken Token; }");

        var token = TestContext.Current.CancellationToken;
        using var loaded = await app.App.CSharp.OpenProject("Debug", skipRestore: false, token);
        var compilation = Assert.IsAssignableFrom<Compilation>(await loaded.Project.GetCompilationAsync(token));
        Assert.Null(loaded.RestoreError);
        Assert.Empty(
            compilation.GetDiagnostics(token).Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error)
        );
        Assert.Null(CSharpMigrations.ValidateV9Target(compilation, null, token));
        Assert.Contains(loaded.LoadFailures, failure => failure.Contains("Shared", StringComparison.Ordinal));

        using var target = await AppCSharp.HydrateTarget(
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
              <PropertyGroup>
                <TargetFramework>net10.0</TargetFramework>
                <NuGetAudit>false</NuGetAudit>
              </PropertyGroup>
              <Target Name="InstallHooks" BeforeTargets="Restore;CollectPackageReferences;CoreCompile" Condition="'$(HUSKY)' != '0'">
                <Error Text="Installing hooks requires a Git checkout." />
              </Target>
            </Project>
            """
        );
        app.Write("App.cs", "public class App { }");

        var token = TestContext.Current.CancellationToken;
        var before = Environment.GetEnvironmentVariable("HUSKY");
        using var loaded = await app.App.CSharp.OpenProject("Debug", skipRestore: false, token);

        Assert.Null(loaded.RestoreError);
        Assert.Empty(loaded.LoadFailures);
        Assert.Equal(before, Environment.GetEnvironmentVariable("HUSKY"));
        Assert.True(app.App.CSharp.HasRestoredAssets());

        // Reopening with skipRestore reuses obj/project.assets.json cleanly.
        using var reopened = await app.App.CSharp.OpenProject("Debug", skipRestore: true, token);
        Assert.Null(reopened.RestoreError);
        Assert.Empty(reopened.LoadFailures);
    }

    [Fact]
    public async Task HydrateTarget_KeepsConfigurationsAliveUntilDisposed()
    {
        using var debug = new TrackingWorkspace();
        using var release = new TrackingWorkspace();
        var configurations = new List<string>();
        using var target = await AppCSharp.HydrateTarget(
            ["Debug", "Release"],
            (configuration, _) =>
            {
                configurations.Add(configuration);
                return Task.FromResult(CreateLoaded(configuration == "Debug" ? debug : release, V9Reference));
            },
            CSharpMigrations.ValidateV9Target,
            TestContext.Current.CancellationToken
        );

        Assert.Equal(["Debug", "Release"], configurations);
        Assert.Equal(2, target.Projects.Count);
        Assert.Null(target.Problem);
        Assert.False(debug.IsDisposed);
        Assert.False(release.IsDisposed);
        target.Dispose();
        Assert.True(debug.IsDisposed);
        Assert.True(release.IsDisposed);
    }

    [Fact]
    public async Task HydrateTarget_UnusableRelease_DiscardsAndDisposesBothConfigurations()
    {
        using var debug = new TrackingWorkspace();
        using var release = new TrackingWorkspace();
        using var target = await AppCSharp.HydrateTarget(
            ["Debug", "Release"],
            (configuration, _) =>
                Task.FromResult(
                    configuration == "Debug" ? CreateLoaded(debug, V9Reference) : CreateLoaded(release, V8Reference)
                ),
            CSharpMigrations.ValidateV9Target,
            TestContext.Current.CancellationToken
        );

        Assert.Empty(target.Projects);
        Assert.Equal("Release: the compilation does not resolve the Altinn.App v9 API", target.Problem);
        Assert.True(debug.IsDisposed);
        Assert.True(release.IsDisposed);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task HydrateTarget_InterruptedRelease_DisposesDebug_AndPropagatesOnlyCancellation(bool canceled)
    {
        using var debug = new TrackingWorkspace();
        Task<LoadedProject> Open(string configuration, CancellationToken _)
        {
            if (configuration == "Debug")
            {
                return Task.FromResult(CreateLoaded(debug, V9Reference));
            }
            if (canceled)
            {
                throw new OperationCanceledException();
            }
            throw new InvalidOperationException("MSBuild unavailable");
        }

        if (canceled)
        {
            await Assert.ThrowsAsync<OperationCanceledException>(() =>
                AppCSharp.HydrateTarget(
                    ["Debug", "Release"],
                    Open,
                    CSharpMigrations.ValidateV9Target,
                    TestContext.Current.CancellationToken
                )
            );
        }
        else
        {
            using var target = await AppCSharp.HydrateTarget(
                ["Debug", "Release"],
                Open,
                CSharpMigrations.ValidateV9Target,
                TestContext.Current.CancellationToken
            );
            Assert.Empty(target.Projects);
            Assert.NotNull(target.Problem);
            Assert.Contains("MSBuild unavailable", target.Problem, StringComparison.Ordinal);
        }
        Assert.True(debug.IsDisposed);
    }

    private static LoadedProject CreateLoaded(Workspace workspace, MetadataReference reference)
    {
        var id = ProjectId.CreateNewId();
        var project =
            workspace
                .CurrentSolution.AddProject(id, "App", "App", LanguageNames.CSharp)
                .WithProjectCompilationOptions(id, new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary))
                .WithProjectMetadataReferences(id, [.. RuntimeReferences, reference])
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
