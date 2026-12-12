using Altinn.Studio.Cli.Upgrade;
using Altinn.Studio.Cli.Upgrade.v8Tov9.CSharpApiMigration;
using Altinn.Studio.StudioctlServer.Studioctl;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Studioctl.Tests.Upgrade.v8Tov9;

/// <summary>
/// Covers the usability gates that decide between exact semantic detection and the syntax fallback
/// (<see cref="V8CompilationLoader.EvaluateCompilation"/>), and how the outcome is reported into the
/// upgrade run. The restore/design-time-build plumbing needs a real SDK and network and is exercised
/// manually; the gates are what encode the "graceful fallback" contract, so they are pinned offline here.
/// </summary>
public sealed class V8CompilationLoaderTests
{
    private const string ProbeTypeSource = """
        namespace Altinn.App.Core.Features
        {
            public interface IProcessTaskEnd { }
        }
        """;

    private static readonly Lazy<IReadOnlyList<MetadataReference>> _runtimeReferences = new(static () =>
        (
            AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES") as string
            ?? throw new InvalidOperationException("TRUSTED_PLATFORM_ASSEMBLIES not available")
        )
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .Select(static path => (MetadataReference)MetadataReference.CreateFromFile(path))
            .ToList()
    );

    private static Compilation Compile(params string[] sources) =>
        CSharpCompilation.Create(
            "Altinn.Application",
            sources.Select(static source => CSharpSyntaxTree.ParseText(source)),
            references: null,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary)
        );

    private static Compilation CompileWithRuntime(CSharpParseOptions parseOptions, params string[] sources) =>
        CSharpCompilation.Create(
            "Altinn.Application",
            sources.Select(source =>
                CSharpSyntaxTree.ParseText(
                    source,
                    parseOptions,
                    cancellationToken: TestContext.Current.CancellationToken
                )
            ),
            _runtimeReferences.Value,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary)
        );

    [Fact]
    public void NullCompilation_FallsBack()
    {
        var result = V8CompilationLoader.EvaluateCompilation(null, [], null, CancellationToken.None);

        Assert.Null(result.Compilation);
        Assert.IsType<CompilationIssue.NoSourceCompilation>(result.Problem);
    }

    [Fact]
    public void MissingProbeType_FallsBack_WithTheLoadFailureAsContext()
    {
        // A degraded design-time build returns a compilation with no usable references; the probe
        // type is what rejects it, and the workspace's failure diagnostic is the context.
        var result = V8CompilationLoader.EvaluateCompilation(
            Compile("public class App { }"),
            ["Msbuild failed: The TargetFramework value '' was not recognized"],
            new CompilationIssue.Restore(1, null),
            CancellationToken.None
        );

        Assert.Null(result.Compilation);
        var problem = Assert.IsType<CompilationIssue.MissingSourceApi>(result.Problem);
        Assert.Contains("TargetFramework", Assert.IsType<CompilationIssue.Load>(problem.Cause).Diagnostic);
    }

    [Fact]
    public void MissingProbeType_FallsBack_WithTheRestoreErrorAsContext()
    {
        var result = V8CompilationLoader.EvaluateCompilation(
            Compile("public class App { }"),
            [],
            new CompilationIssue.Restore(1, "error NU1301: Unable to load the service index"),
            CancellationToken.None
        );

        Assert.Null(result.Compilation);
        var problem = Assert.IsType<CompilationIssue.MissingSourceApi>(result.Problem);
        Assert.Contains("NU1301", Assert.IsType<CompilationIssue.Restore>(problem.Cause).Diagnostic);
    }

    [Fact]
    public void CompileErrors_FallBack_NamingTheFirstError()
    {
        // References are deliberately absent, so `object` etc. do not resolve - any error works; the
        // contract is that binding never runs against half-broken code, and the reason is actionable.
        var result = V8CompilationLoader.EvaluateCompilation(
            Compile(ProbeTypeSource, "public class Broken { public Missing Field; }"),
            [],
            null,
            CancellationToken.None
        );

        Assert.Null(result.Compilation);
        var problem = Assert.IsType<CompilationIssue.SourceErrors>(result.Problem);
        Assert.StartsWith("CS", problem.Code, StringComparison.Ordinal);
        Assert.True(problem.Count > 0);
    }

    [Fact]
    public void UsableCompilation_IsReturned()
    {
        var result = V8CompilationLoader.EvaluateCompilation(
            CompileWithRuntime(CSharpParseOptions.Default, ProbeTypeSource),
            [],
            null,
            TestContext.Current.CancellationToken
        );

        Assert.NotNull(result.Compilation);
        Assert.Null(result.Problem);
    }

    [Fact]
    public void CSharp14Syntax_Compiles_SoDetectionStaysSemantic()
    {
        // Apps on net10.0 default to C# 14, and the loader compiles them with the Roslyn the server
        // ships, not with the app's SDK. A shipped Roslyn older than the app's language rejects these
        // constructs although `dotnet build` passes, and every C# migration quietly degrades to syntax.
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

        var result = V8CompilationLoader.EvaluateCompilation(
            CompileWithRuntime(
                CSharpParseOptions.Default.WithLanguageVersion(LanguageVersion.CSharp14),
                ProbeTypeSource,
                source
            ),
            [],
            null,
            TestContext.Current.CancellationToken
        );

        Assert.Null(result.Problem);
        Assert.NotNull(result.Compilation);
    }

    [Fact]
    public async Task LoadAsync_ReportsUsableCompilation_AsOkOnItsOwnStep()
    {
        var report = new UpgradeReport();
        var compilation = Compile(ProbeTypeSource);

        var result = await V8CompilationLoader.LoadAsync(
            report,
            () => Task.FromResult(new SemanticAnalysis(compilation, null)),
            TestContext.Current.CancellationToken
        );

        Assert.Same(compilation, result.Compilation);
        var finding = Assert.Single(report.Findings);
        Assert.Equal("analysis.semantic", finding.Code);
        Assert.True(finding.RequireDetail<SourceAnalysis>().Elapsed >= TimeSpan.Zero);
        var step = Assert.Single(report.RenderedSteps);
        Assert.Equal("Semantic analysis", step.Name);
        var message = Assert.Single(step.Messages);
        Assert.Equal(UpgradeMessageStatus.Ok, message.Status);
        Assert.Contains("exact symbol information", message.Text);
    }

    [Fact]
    public async Task LoadAsync_ReportsUnavailableAnalysis_AsWarningWithTheReason()
    {
        var report = new UpgradeReport();

        var result = await V8CompilationLoader.LoadAsync(
            report,
            () => Task.FromResult(SemanticAnalysis.Unavailable(new CompilationIssue.NoSourceCompilation())),
            TestContext.Current.CancellationToken
        );

        Assert.Null(result.Compilation);
        var message = Assert.Single(Assert.Single(report.RenderedSteps).Messages);
        Assert.Equal(UpgradeMessageStatus.Warning, message.Status);
        Assert.Contains("falling back to syntax-based detection", message.Text);
        Assert.Contains("the project produced no compilation", message.Text);
    }

    [Fact]
    public async Task LoadAsync_ReportsLoadFailure_AsWarningInsteadOfThrowing()
    {
        var report = new UpgradeReport();

        var result = await V8CompilationLoader.LoadAsync(
            report,
            () => throw new InvalidOperationException("MSBuild could not be located"),
            TestContext.Current.CancellationToken
        );

        Assert.Null(result.Compilation);
        Assert.Equal(new CompilationIssue.Load("MSBuild could not be located"), result.Problem);
        var message = Assert.Single(Assert.Single(report.RenderedSteps).Messages);
        Assert.Equal(UpgradeMessageStatus.Warning, message.Status);
        Assert.Contains("MSBuild could not be located", message.Text);
    }

    [Fact]
    public async Task LoadAsync_PropagatesCancellation()
    {
        var report = new UpgradeReport();
        await Assert.ThrowsAsync<OperationCanceledException>(() =>
            V8CompilationLoader.LoadAsync(
                report,
                () => throw new OperationCanceledException(),
                TestContext.Current.CancellationToken
            )
        );
    }
}
