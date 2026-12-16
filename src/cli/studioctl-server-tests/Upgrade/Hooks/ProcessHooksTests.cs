using System.Text;
using Altinn.Studio.Cli.Upgrade.V8ToV9;
using Altinn.Studio.Common.AppTesting;
using Altinn.Studio.Common.Domain.App;
using static Studioctl.Tests.Upgrade.Hooks.HookExamples;

namespace Studioctl.Tests.Upgrade.Hooks;

public sealed class ProcessHooksTests
{
    private const string Path = "App/logic/Hook.cs";
    private static readonly string _source = InApp(
        """
        public class Hook : IProcessTaskEnd
        {
            // Behold også æøå.
            public Task End(string taskId,Instance instance)=>Task.CompletedTask;
        }
        """
    );

    [Fact]
    public async Task WithoutProjectLeavesTheHookForTheRemovedApiCheck()
    {
        var run = await UpgradeRun.Of(TestApp.Empty().WithFile(Path, _source), new ProcessHooks(), new RemovedApis());
        Assert.Equal(_source, run.Text(Path));
        Assert.Contains(run.Findings, f => f.Code == "csharp.rewrite.hooksNotPorted");
        Assert.Contains(run.Step("csharp.removedApis").Findings, f => f.Evidence.Any(e => e.Path.Value == Path));
    }

    [Fact]
    public async Task RunningAgainKeepsTheHandlerAndItsRegistration()
    {
        var app = TestApp
            .Empty()
            .WithFile(Path, _source)
            .WithFile("App/Program.cs", Program("services.AddTransient<IProcessTaskEnd, Hook>();"));
        var first = await ConvertHooks(app);
        Assert.Contains("ShouldRunForTask", first.Run.Text(Path));
        var second = await UpgradeRun.Of(first.Run.Result.Given(V8Code.Analysis, Target.Value), new ProcessHooks());
        Assert.Empty(second.Step("csharp.processHooks").Findings);
        Assert.Equal(first.Run.Text(Path), second.Text(Path));
        Assert.Equal(first.Run.Text("App/Program.cs"), second.Text("App/Program.cs"));
    }

    [Fact]
    public async Task OnlyUnconvertedReferencesRemain()
    {
        var app = TestApp
            .Empty()
            .WithFile(Path, _source)
            .WithFile(
                "App/Blocked.cs",
                _source
                    .Replace("class Hook", "class Blocked", StringComparison.Ordinal)
                    .Replace("public Task", "public virtual Task", StringComparison.Ordinal)
            )
            .WithFile(
                "App/Program.cs",
                Program(
                    "services.AddTransient<IProcessTaskEnd, Hook>();",
                    "services.AddTransient<IProcessTaskEnd, Blocked>();"
                )
            );
        var run = await UpgradeRun.Of(
            UpgradeRun.Snapshot(app).Given(V8Code.Analysis, SourceProject.Value),
            new ProcessHooks(),
            new RemovedApis()
        );
        var evidence = run.Step("csharp.removedApis").Findings.SelectMany(f => f.Evidence).ToList();
        Assert.DoesNotContain(evidence, e => e.Path.Value == Path || e.Path.Value == "App/Program.cs" && e.Line == 11);
        Assert.Contains(evidence, e => e.Path.Value == "App/Blocked.cs");
        Assert.Contains(evidence, e => e.Path.Value == "App/Program.cs" && e.Line == 12);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(false, true)]
    public async Task KeepsEncodingAndComments(bool bom, bool latin)
    {
        Encoding encoding = latin ? Encoding.Latin1 : new UTF8Encoding(bom);
        var source = _source.ReplaceLineEndings("\r\n");
        byte[] bytes = [.. encoding.GetPreamble(), .. encoding.GetBytes(source)];
        var result = await ConvertHooks(TestApp.Empty().WithFile(Path, bytes));
        var output = result.Run.Result.Find(AppPath.Parse(Path))?.Content.Bytes.ToArray() ?? [];
        Assert.Equal(bom, output.AsSpan().StartsWith(Encoding.UTF8.GetPreamble()));
        var code = encoding.GetString(output);
        Assert.Contains("æøå.", code);
        Assert.Contains("ShouldRunForTask", code);
        Assert.Equal(code, code.ReplaceLineEndings("\r\n"));
    }

    [Fact]
    public async Task ImportedNamesAreShortUnlessShadowed()
    {
        var source = "using Altinn.App.Core.Features.Process;\nusing HandlerResult = System.String;\n" + _source;
        var result = await ConvertHooks(TestApp.Empty().WithFile(Path, source));
        Assert.Contains($"Task<{HandlerResult}> Execute(OnTaskEndingContext context)", result.Run.Text(Path));
        result.Compiles(Target.Value);
    }
}
