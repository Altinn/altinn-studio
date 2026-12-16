using Altinn.Studio.Cli.Upgrade;
using Altinn.Studio.Cli.Upgrade.V8ToV9;
using Altinn.Studio.Common.AppTesting;

namespace Studioctl.Tests.Upgrade;

internal static class ScenarioSource
{
    public static async Task AssertNotChecked(TestApp app, KnownScenarios migration)
    {
        var run = await UpgradeRun.Of(V8App.WithoutProject(app), migration);
        var step = run.Step(migration.Id);
        Assert.Equal(StepStatus.Completed, step.Status);
        var skipped = Assert.Single(step.Findings);
        Assert.Equal("csharp.rewrite.scenariosNotChecked", skipped.Code);
        Assert.Equal(FindingKind.Unchanged, skipped.Kind);
        Assert.Equal("Not checked without the app's v8 compilation", skipped.Message);
        foreach (var path in app.Paths)
            Assert.Equal(app.ReadText(path), run.Text(path));
    }

    public static int LineOf(string source, string text)
    {
        var index = source.IndexOf(text, StringComparison.Ordinal);
        return index < 0
            ? throw new ArgumentException($"Not in the fixture: {text}", nameof(text))
            : source[..index].Count(static c => c == '\n') + 1;
    }

    public static string Replace(string text, string old, string replacement) =>
        text.Contains(old, StringComparison.Ordinal)
            ? text.Replace(old, replacement, StringComparison.Ordinal)
            : throw new ArgumentException($"Not in the fixture: {old}", nameof(old));
}
