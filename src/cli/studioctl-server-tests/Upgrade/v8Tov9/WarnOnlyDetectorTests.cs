using System.Text.Json;
using Altinn.Studio.Cli.Upgrade;
using Altinn.Studio.Cli.Upgrade.v8Tov9;
using Altinn.Studio.Cli.Upgrade.v8Tov9.CSharpApiMigration;
using Altinn.Studio.StudioctlServer.Studioctl;

namespace Studioctl.Tests.Upgrade.v8Tov9;

public sealed class WarnOnlyDetectorTests
{
    private static readonly CSharpApiMatch[] _matches = [new("A.cs", 1, "Symbol")];

    [Fact]
    public void Report_MarksOnlyTheDecisionAsManual()
    {
        var reported = WarnOnlyDetector.Report(ApiAction.PortTaskEvents, _matches);

        Assert.Equal(2, reported.Findings.Count);
        var summary = reported.Findings[0];
        Assert.Equal("v9.api.portTaskEvents", summary.Code);
        Assert.Equal(UpgradeFindingKind.Manual, summary.Kind);
        var site = reported.Findings[1];
        Assert.Equal("v9.api.portTaskEvents", site.Code);
        Assert.Equal(UpgradeFindingKind.Warning, site.Kind);
        Assert.Equal(MigrationStatus.Manual, reported.Status);
    }

    [Fact]
    public void Advise_KeepsWorkingAppsOutOfManualFollowUp()
    {
        var advised = WarnOnlyDetector.Advise(ApiAction.ReviewClientPackage, _matches);

        Assert.Equal(2, advised.Findings.Count);
        Assert.All(
            advised.Findings,
            finding =>
            {
                Assert.Equal("v9.api.reviewClientPackage", finding.Code);
                Assert.Equal(UpgradeFindingKind.Warning, finding.Kind);
            }
        );
        Assert.Equal(MigrationStatus.Completed, advised.Status);
        Assert.Empty(advised.Todos);
    }

    [Fact]
    public void Combine_KeepsActionsSeparateAndDeduplicatesEachActionsEvidence()
    {
        var one = WarnOnlyDetector.Report(
            ApiAction.PortTaskEvents,
            [new("B.cs", 2, "Handler"), .. _matches, .. _matches]
        );
        var two = WarnOnlyDetector.Report(ApiAction.PortProcessEnd, _matches);

        var combined = WarnOnlyDetector.Combine(one, two);

        var summaries = combined.Findings.Where(f => f.RequiresManualWork).ToArray();
        Assert.Equal(["v9.api.portTaskEvents", "v9.api.portProcessEnd"], summaries.Select(f => f.Code));
        Assert.Equal(
            [new UpgradeEvidence("App/A.cs", 1, "Symbol"), new UpgradeEvidence("App/B.cs", 2, "Handler")],
            summaries[0].Evidence
        );
        Assert.Equal([new UpgradeEvidence("App/A.cs", 1, "Symbol")], summaries[1].Evidence);
    }

    [Fact]
    public async Task DistinctConfigurationArgumentsAreLocalDetailsOfOneSourceLocation()
    {
        using var app = new TempAppFolder();
        var project = app.Write("App.csproj", "<Project />");
        const string first = """services.ConfigureMaskinportenClient("private-z");""";
        const string second = """services.ConfigureMaskinportenClient("private-a");""";
        app.Write("Program.cs", first + second + first);
        var progress = new List<UpgradeProgress>();
        var report = new UpgradeReport(progress.Add);

        var pipeline = app.Pipeline(report, CancellationToken.None);
        await pipeline.Run(new CSharpMigrations(project, null).RemovedApiCheck());

        Assert.Equal(MigrationStatus.Manual, pipeline.Status);
        Assert.Equal(
            "csharp.removedApis",
            Assert.Single(progress, p => p.State == UpgradeActivityState.Started).RuleId
        );
        var step = Assert.Single(report.Steps);
        Assert.Same(step, Assert.Single(progress, item => item.State == UpgradeActivityState.Manual).Step);
        var findings = report.Findings.ToArray();
        Assert.Equal(3, findings.Length);
        var summary = Assert.Single(findings, f => f.RequiresManualWork);
        Assert.Equal("v9.api.removeClientOverride", summary.Code);
        Assert.DoesNotContain("private-", JsonSerializer.Serialize(summary), StringComparison.Ordinal);
        Assert.All(
            findings,
            finding =>
            {
                Assert.Equal("v9.api.removeClientOverride", finding.Code);
                Assert.Equal(
                    new UpgradeEvidence("App/Program.cs", 1, "ConfigureMaskinportenClient"),
                    Assert.Single(finding.Evidence)
                );
                Assert.DoesNotContain("private-", JsonSerializer.Serialize(finding.Evidence), StringComparison.Ordinal);
            }
        );
        var messages = Assert.Single(report.RenderedSteps).Messages;
        Assert.Single(messages, message => message.Status == UpgradeMessageStatus.Todo);
        Assert.Equal(
            [
                """Program.cs:1: ConfigureMaskinportenClient("private-a")""",
                """Program.cs:1: ConfigureMaskinportenClient("private-z")""",
            ],
            messages.Where(m => m.Status == UpgradeMessageStatus.Warning).Select(m => m.Text)
        );
    }

    [Fact]
    public void DeclarationAndCallOnOneLineKeepTheirOwnCounts()
    {
        using var app = new TempAppFolder();
        app.Write(
            "Sender.cs",
            "class Sender { void SendEFormidlingShipment(Instance item, object data) => SendEFormidlingShipment(item); }"
        );
        var scanner = app.Scan();

        var result = new LegacyEFormidlingCodeDetector(scanner).Detect();

        Assert.Equal(3, result.Findings.Count);
        var summary = Assert.Single(result.Findings, f => f.RequiresManualWork);
        Assert.Equal("v9.api.updateShipmentInterfaces", summary.Code);
        Assert.Equal(
            new UpgradeEvidence("App/Sender.cs", 1, "SendEFormidlingShipment"),
            Assert.Single(summary.Evidence)
        );
        Assert.Equal(
            ["Sender.cs:1: SendEFormidlingShipment(1 arg)", "Sender.cs:1: SendEFormidlingShipment(2 param)"],
            result.Warnings
        );
    }

    [Fact]
    public void ConstructorExpressionStaysOutOfSavedEvidence()
    {
        using var app = new TempAppFolder();
        app.Write("Letter.cs", """new SendCorrespondencePayload(request, GetToken("private-value"));""");
        var scanner = app.Scan();

        var result = new LegacyCorrespondenceCodeDetector(scanner).Detect();

        Assert.Equal(2, result.Findings.Count);
        var summary = Assert.Single(result.Findings, f => f.RequiresManualWork);
        Assert.Equal("v9.api.replaceAuthorisation", summary.Code);
        Assert.Equal("new SendCorrespondencePayload", Assert.Single(summary.Evidence).Symbol);
        Assert.DoesNotContain("private-value", JsonSerializer.Serialize(summary), StringComparison.Ordinal);
        var site = Assert.Single(result.Findings, f => !f.RequiresManualWork);
        Assert.Equal("new SendCorrespondencePayload", Assert.Single(site.Evidence).Symbol);
        Assert.DoesNotContain("private-value", JsonSerializer.Serialize(site.Evidence), StringComparison.Ordinal);
        Assert.Equal(
            """Letter.cs:1: new SendCorrespondencePayload(.., GetToken("private-value"))""",
            Assert.Single(result.Warnings)
        );
    }
}
