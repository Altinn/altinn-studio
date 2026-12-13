using Altinn.Studio.Cli.Upgrade;
using Altinn.Studio.Cli.Upgrade.v8Tov9;
using Altinn.Studio.Cli.Upgrade.v8Tov9.CSharpApiMigration;
using Altinn.Studio.StudioctlServer.Studioctl;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace Studioctl.Tests.Upgrade.v8Tov9;

public sealed class GeneratedTypeReferenceFinalizationStepTests : IDisposable
{
    private readonly TempAppFolder _app = new();

    public void Dispose() => _app.Dispose();

    private Task Run(
        UpgradeReport report,
        CSharpSourceScanner scanner,
        bool skipSemanticAnalysis,
        Func<CancellationToken, Task<AppTarget>> loadTarget,
        CancellationToken token
    ) =>
        _app.Pipeline(report, token)
            .Run(GeneratedTypeReferenceFinalizer.Rule(scanner, skipSemanticAnalysis, loadTarget));

    private CSharpSourceScanner CreateScanner(bool markReference)
    {
        _app.Write("Types.cs", "class C { global::System.Threading.CancellationToken token; }");
        var scanner = _app.Scan();
        if (markReference)
        {
            var file = scanner.Files.Single(f => f.RelativePath == "Types.cs");
            var type = Assert.Single(file.Root.DescendantNodes().OfType<VariableDeclarationSyntax>()).Type;
            scanner.Update(
                file,
                file.Root.ReplaceNode(
                    type,
                    GeneratedTypeReferenceFinalizer.Reference("System.Threading.CancellationToken")
                )
            );
        }
        FileInstallation.ApplyAll(scanner.Complete().Edits);
        return scanner;
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, true)]
    public async Task UnneededOrDisabledCleanup_DoesNotLoadTheTarget(bool markReference, bool skipSemanticAnalysis)
    {
        var scanner = CreateScanner(markReference);
        var original = _app.Read("Types.cs");
        var report = new UpgradeReport();

        await Run(
            report,
            scanner,
            skipSemanticAnalysis,
            _ => throw new InvalidOperationException("Target loading must not run"),
            TestContext.Current.CancellationToken
        );

        Assert.Equal(original, _app.Read("Types.cs"));
        Assert.DoesNotContain(
            report.RenderedSteps.SelectMany(step => step.Messages),
            message => message.Status == UpgradeMessageStatus.Warning
        );
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task UnavailableTarget_PreservesTheRewriteAndEarlierManualWork(bool throwDuringLoad)
    {
        var scanner = CreateScanner(markReference: true);
        var original = _app.Read("Types.cs");
        var report = new UpgradeReport();

        report.Record("earlier", new MigrationResult([UpgradeFinding.Manual("earlier.portApi", "Port API manually.")]));

        await Run(
            report,
            scanner,
            skipSemanticAnalysis: false,
            _ =>
                throwDuringLoad
                    ? throw new InvalidOperationException("Target SDK unavailable")
                    : Task.FromResult(AppTarget.Unavailable("Target SDK unavailable")),
            TestContext.Current.CancellationToken
        );

        Assert.Equal(original, _app.Read("Types.cs"));
        Assert.Equal(UpgradeMessageStatus.Todo, Assert.Single(report.RenderedSteps[0].Messages).Status);
        var cleanup = Assert.Single(report.RenderedSteps[1].Messages);
        Assert.Equal(UpgradeMessageStatus.Warning, cleanup.Status);
        Assert.Contains("Target SDK unavailable", cleanup.Text);
    }

    [Fact]
    public async Task ConditionalCompilation_ReportsWhyNamesWereKeptQualified()
    {
        var scanner = CreateScanner(markReference: true);
        var original = _app.Read("Types.cs");
        var report = new UpgradeReport();

        using var workspace = new AdhocWorkspace();
        var project = workspace
            .AddProject("App", LanguageNames.CSharp)
            .AddDocument("Conditional.cs", SourceText.From("#if DEBUG\nclass DebugOnly { }\n#endif\n"))
            .Project;

        await Run(
            report,
            scanner,
            skipSemanticAnalysis: false,
            _ => Task.FromResult(new AppTarget([project], null)),
            TestContext.Current.CancellationToken
        );

        var message = Assert.Single(Assert.Single(report.RenderedSteps).Messages);
        Assert.Equal(UpgradeMessageStatus.Skip, message.Status);
        Assert.Contains("conditional compilation", message.Text);
        Assert.Equal(original, _app.Read("Types.cs"));
    }

    [Fact]
    public async Task ConditionalCompilationInAppSource_SkipsTargetLoading()
    {
        _app.Write("Conditional.cs", "#if DEBUG\nclass DebugOnly { }\n#endif\n");
        var scanner = CreateScanner(markReference: true);
        var original = _app.Read("Types.cs");
        var report = new UpgradeReport();

        await Run(
            report,
            scanner,
            skipSemanticAnalysis: false,
            _ => throw new InvalidOperationException("Target loading must not run when source uses #if"),
            TestContext.Current.CancellationToken
        );

        var message = Assert.Single(Assert.Single(report.RenderedSteps).Messages);
        Assert.Equal(UpgradeMessageStatus.Skip, message.Status);
        Assert.Contains("conditional compilation", message.Text);
        Assert.Equal(original, _app.Read("Types.cs"));
    }

    [Fact]
    public async Task CancellationDuringTargetLoading_Propagates()
    {
        var scanner = CreateScanner(markReference: true);
        var original = _app.Read("Types.cs");
        var report = new UpgradeReport();
        using var cancellation = new CancellationTokenSource();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            Run(
                report,
                scanner,
                skipSemanticAnalysis: false,
                token =>
                {
                    cancellation.Cancel();
                    token.ThrowIfCancellationRequested();
                    return Task.FromResult(AppTarget.Unavailable("Not reached"));
                },
                cancellation.Token
            )
        );

        Assert.Equal(original, _app.Read("Types.cs"));
    }
}
