using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Altinn.App.Analyzers;
using Buildalyzer;
using Buildalyzer.IO;
using Buildalyzer.Workspaces;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Diagnostics.Telemetry;

namespace Altinn.App.Benchmarks.Analyzers;

[Config(typeof(Config))]
public class HttpContextAccessorUseAnalyzerBenchmarks
{
    private AdhocWorkspace _workspace;
    private Project _project;
    private CompilationWithAnalyzersOptions _options;
    private ImmutableArray<DiagnosticAnalyzer> _analyzers;

    [GlobalSetup]
    public void Setup()
    {
        var dir = Fixture.ProjectFolder;

        var manager = new AnalyzerManager();
        var projectFile = Path.Join(
            dir.FullName,
            "..",
            "..",
            "test",
            "Altinn.App.Analyzers.Tests",
            "testapp",
            "App",
            "App.csproj"
        );
        var analyzer =
            manager.GetProject(IOPath.Parse(Path.GetFullPath(projectFile)))
            ?? throw new System.InvalidOperationException($"Buildalyzer found no project at {projectFile}");
        _workspace = analyzer.GetWorkspace();
        var solution = _workspace.CurrentSolution;
        _project = solution.Projects.Single(p => p.Name == "App");
        _analyzers = [new HttpContextAccessorUsageAnalyzer()];

        var analyzerOptions = new AnalyzerOptions(ImmutableArray<AdditionalText>.Empty);
        _options = new CompilationWithAnalyzersOptions(
            analyzerOptions,
            static (ex, analyzer, diagnostic) => throw ex,
            concurrentAnalysis: true,
            logAnalyzerExecutionTime: true
        );
    }

    [Benchmark]
    public async Task<(ImmutableArray<Diagnostic> Diagnostics, AnalyzerTelemetryInfo Telemetry)> Analyze()
    {
        var compilation = await _project.GetCompilationAsync();
        var compilationWithAnalyzers = compilation.WithAnalyzers(_analyzers, _options);

        var result = await compilationWithAnalyzers.GetAnalysisResultAsync(default);
        var diagnostics = result.GetAllDiagnostics();
        var telemetry = result.AnalyzerTelemetryInfo;
        return (diagnostics, telemetry[_analyzers[0]]);
    }

    private sealed class Config : ManualConfig
    {
        public Config()
        {
            this.SummaryStyle = SummaryStyle.Default.WithRatioStyle(RatioStyle.Trend);
            this.AddDiagnoser(MemoryDiagnoser.Default);
            // this.AddDiagnoser(new DotTraceDiagnoser());
            this.AddColumn(RankColumn.Arabic);
            this.Orderer = new DefaultOrderer(SummaryOrderPolicy.SlowestToFastest, MethodOrderPolicy.Declared);
        }
    }
}
