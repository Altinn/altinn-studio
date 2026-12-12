using Altinn.Studio.StudioctlServer.Upgrades.Migrations.v8Tov9;
using Altinn.Studio.StudioctlServer.Upgrades.Migrations.v8Tov9.CSharpApiMigration;

namespace Altinn.Studio.StudioctlServer.Upgrades.Tests.v8Tov9;

public sealed class WarnOnlyDetectorTests
{
    private static readonly ApiAction _action = new("Process", "portEvents", "Port event handlers");
    private static readonly CSharpApiMatch[] _matches = [new("A.cs", 1, "Symbol")];

    [Fact]
    public void Report_MarksSummaryAsTodo()
    {
        var reported = WarnOnlyDetector.Report(_action, "summary", _matches);

        // The summary names the removed API and what to port it to, so it is the to-do; the locations
        // under it are the evidence, and stay warnings.
        Assert.Contains("summary", Assert.Single(reported.Todos), StringComparison.Ordinal);
        Assert.Contains(reported.Warnings, w => w.Contains("A.cs", StringComparison.Ordinal));
    }

    [Fact]
    public void Advise_MarksSummaryAsWarning()
    {
        var advised = WarnOnlyDetector.Advise(_action, "summary", _matches);

        // The matched usages still compile and run, so the same summary is only a warning here - a
        // working app must not be given an exit code that says "needs manual follow-up".
        Assert.Contains(advised.Warnings, w => w.Contains("summary", StringComparison.Ordinal));
        Assert.Contains(advised.Warnings, w => w.Contains("A.cs", StringComparison.Ordinal));
        Assert.Empty(advised.Todos);
        Assert.Equal(UpgradeSeverity.Review, Assert.Single(advised.Findings).Severity);
    }

    [Fact]
    public void Combine_KeepsActionsSeparateAndDeduplicatesEachActionsEvidence()
    {
        var one = WarnOnlyDetector.Report(_action, "summary", [new("B.cs", 2, "Handler"), .. _matches, .. _matches]);
        var two = WarnOnlyDetector.Report(new("Process", "portProcessEnd", "Port process end"), "summary", _matches);

        var combined = WarnOnlyDetector.Combine(one, two);

        Assert.Equal(["portEvents", "portProcessEnd"], combined.Findings.Select(f => f.ActionId));
        var finding = combined.Findings[0];
        Assert.Equal(UpgradeSeverity.Manual, finding.Severity);
        Assert.Equal(
            [new UpgradeEvidence("App/A.cs", 1, "Symbol"), new UpgradeEvidence("App/B.cs", 2, "Handler")],
            finding.Evidence
        );
    }

    [Fact]
    public async Task RemovedApis_KeepConfigurationArgumentsOutOfSavedEvidence()
    {
        using var app = new TempAppFolder();
        var project = app.Write("App.csproj", "<Project />");
        app.Write("Program.cs", """services.ConfigureMaskinportenClient("private-section");""");
        var starts = new List<string>();
        var report = new UpgradeReport { StepStarted = (name, _) => starts.Add(name) };

        var pipeline = new MigrationPipeline(app.Root, null, report, CancellationToken.None);
        var result = await pipeline.Run(new CSharpMigrations(project, null).RemovedApiCheck());

        Assert.Equal(MigrationStatus.Manual, result);
        Assert.Equal(["Removed v9 C# APIs"], starts);
        var step = Assert.Single(report.Steps);
        Assert.True(step.Structured);
        Assert.Contains(step.Messages, message => message.Text.Contains("private-section", StringComparison.Ordinal));
        var action = Assert.Single(report.Findings);
        Assert.Equal("Maskinporten", action.Topic);
        Assert.Equal("removeClientOverride", action.ActionId);
        Assert.Equal(
            new UpgradeEvidence("App/Program.cs", 1, "ConfigureMaskinportenClient"),
            Assert.Single(action.Evidence)
        );
    }
}
