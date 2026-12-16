using Altinn.Studio.Cli.Upgrade;
using Altinn.Studio.Cli.Upgrade.V7ToV8;
using Altinn.Studio.Common.AppTesting;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Studioctl.Tests.Upgrade;

public sealed class V7DataProcessorTests
{
    private const string Path = "App/Processor.cs";
    private const string Library = """
        using System.Threading.Tasks;
        namespace Altinn.App.Core.Features;
        public class Instance {}
        public interface IDataProcessor
        {
            Task<bool> ProcessDataRead(Instance instance, System.Guid? dataId, object data);
            Task<bool> ProcessDataWrite(Instance instance, System.Guid? dataId, object data);
        }
        """;
    private static readonly Lazy<CSharpProject> _project = new(() =>
        TestProject.Referencing(("Altinn.App.Core", Library))
    );

    private static Task<UpgradeRun> Run(string code, bool compiled) =>
        UpgradeRun.Of(
            UpgradeRun
                .Snapshot(TestApp.Empty().WithFile(Path, code))
                .WithAnalysis(V7Code.Analysis, compiled ? _project.Value : null),
            new V7DataProcessor()
        );

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ChangesBothSignaturesAndOnlyTheirOwnReturns(bool compiled)
    {
        var run = await Run(
            """
            using System.Threading.Tasks;
            using Altinn.App.Core.Features;
            class Processor : IDataProcessor
            {
                public async Task<bool> ProcessDataWrite(Instance instance, System.Guid? dataId, object data)
                {
                    bool Test() { return true; }
                    System.Func<bool> f = () => { return false; };
                    if (Test()) return true;
                    if (f()) { return await Task.FromResult(false); }
                    return Test();
                }
                public global::System.Threading.Tasks.Task<bool> ProcessDataRead(Instance instance, System.Guid? dataId, object data)
                {
                    return Task.FromResult(false);
                }
            }
            """,
            compiled
        );
        var text = run.Text(Path);
        Assert.Contains(
            "async Task ProcessDataWrite(Instance instance, System.Guid? dataId, object data, object? previousData, string? language)",
            text
        );
        Assert.Contains(
            "global::System.Threading.Tasks.Task ProcessDataRead(Instance instance, System.Guid? dataId, object data, string? language)",
            text
        );
        Assert.Contains("bool Test() { return true; }", text);
        Assert.Contains("() => { return false; };", text);
        Assert.Contains("if (Test()) return;", text);
        Assert.Contains("if (f()) { return; }", text);
        Assert.Contains("Test();", text);
        Assert.Contains("return Task.CompletedTask;", text);
        Assert.Equal(2, run.Findings.Count());
        var v8 = TestProject.Referencing(
            (
                "Altinn.App.Core",
                Library
                    .Replace("Task<bool>", "Task", StringComparison.Ordinal)
                    .Replace(
                        "ProcessDataRead(Instance instance, System.Guid? dataId, object data)",
                        "ProcessDataRead(Instance instance, System.Guid? dataId, object data, string? language)",
                        StringComparison.Ordinal
                    )
                    .Replace(
                        "ProcessDataWrite(Instance instance, System.Guid? dataId, object data)",
                        "ProcessDataWrite(Instance instance, System.Guid? dataId, object data, object? previousData, string? language)",
                        StringComparison.Ordinal
                    )
            )
        );
        var compilation = v8.WithoutCode.AddSyntaxTrees(
            CSharpSyntaxTree.ParseText(text, cancellationToken: TestContext.Current.CancellationToken)
        );
        Assert.DoesNotContain(
            compilation.GetDiagnostics(TestContext.Current.CancellationToken),
            d => d.Severity == DiagnosticSeverity.Error
        );
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task KeepsSideEffectsAndHandlesExpressionBodiesAndNameConflicts(bool compiled)
    {
        var run = await Run(
            """
            using System.Threading.Tasks;
            using Altinn.App.Core.Features;
            class Processor : global::Altinn.App.Core.Features.IDataProcessor
            {
                bool Check() => false;
                public async Task<bool> ProcessDataRead(Instance a, System.Guid? b, object c) => Check();
                public Task<bool> ProcessDataWrite(Instance a, System.Guid? b, object c)
                {
                    var language = "nb";
                    return Task.FromResult(Check());
                }
            }
            """,
            compiled
        );
        Assert.Contains("Check();", run.Text(Path));
        Assert.Contains("object? previousData, string? language2", run.Text(Path));
        Assert.Contains("return Task.FromResult(Check());", run.Text(Path));
    }

    [Fact]
    public async Task RewritesSeveralReturnsInOneBlock()
    {
        var run = await Run(
            """
            using Altinn.App.Core.Features;
            class Processor : IDataProcessor
            {
                public async Task<bool> ProcessDataRead(Instance a, System.Guid? b, object c)
                {
                    return false;
                    return await Check();
                }
            }
            """,
            false
        );
        Assert.Contains("await Check();", run.Text(Path));
        Assert.Equal(2, run.Text(Path).Split("return;").Length - 1);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task LeavesAnotherInterfaceAndAnUpgradedMethod(bool compiled)
    {
        foreach (
            var prefix in new[] { "interface IDataProcessor {}", "using IDataProcessor = Other; interface Other {}" }
        )
        {
            var code =
                prefix
                + " class P : IDataProcessor { public Task<bool> ProcessDataRead(Instance a, System.Guid? b, object c) => null; }";
            Assert.Equal(code, (await Run(code, compiled)).Text(Path));
        }
        const string upgraded =
            "using Altinn.App.Core.Features; class P : IDataProcessor { public Task ProcessDataRead(Instance a, System.Guid? b, object c, string? language) => null; }";
        Assert.Empty((await Run(upgraded, compiled)).Findings);
    }
}
