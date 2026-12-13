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

        var finding = Assert.Single(reported.Findings);
        Assert.Equal("v9.api.portTaskEvents", finding.Code);
        Assert.Equal(UpgradeSeverity.Manual, finding.Severity);
        Assert.Equal(UpgradeDisposition.Manual, finding.Disposition);
        Assert.Equal(MigrationStatus.Manual, reported.Status);
        Assert.Contains("IProcessTaskEnd", Assert.Single(reported.Todos), StringComparison.Ordinal);
        Assert.Equal("A.cs:1: Symbol", Assert.Single(reported.Warnings));
    }

    [Fact]
    public void RemovedApiAndSettingEditShareATopicButKeepTheirOwnPresentations()
    {
        var api = Assert.Single(WarnOnlyDetector.Report(ApiAction.ReplaceAppPaths, _matches).Findings);
        var setting = new SettingChanges(
            AppSettingsMigration.HostName,
            UpgradeDisposition.Verified,
            [new SettingChange("appsettings.json", null)]
        ).Finding();

        Assert.Equal(setting.Topic, api.Topic);
        Assert.Same(ApiAction.ReplaceAppPaths, api.RequireDetail<RemovedApiSites>().Action);
        Assert.Collection(
            UpgradePresentation.RenderFindings([api, setting]),
            message => Assert.StartsWith("AppSettings.AppBasePath", message.Text, StringComparison.Ordinal),
            message => Assert.Equal("A.cs:1: Symbol", message.Text),
            message => Assert.Contains(AppSettingsMigration.HostName, message.Text, StringComparison.Ordinal)
        );
    }

    [Fact]
    public void Advise_KeepsWorkingAppsOutOfManualFollowUp()
    {
        var advised = WarnOnlyDetector.Advise(ApiAction.ReviewClientPackage, _matches);

        var finding = Assert.Single(advised.Findings);
        Assert.Equal("v9.api.reviewClientPackage", finding.Code);
        Assert.Equal(UpgradeSeverity.Review, finding.Severity);
        Assert.Equal(UpgradeDisposition.Advisory, finding.Disposition);
        Assert.Equal(MigrationStatus.Completed, advised.Status);
        Assert.Empty(advised.Todos);
        Assert.Collection(
            advised.Warnings,
            summary => Assert.Contains("no action is required", summary, StringComparison.Ordinal),
            site => Assert.Equal("A.cs:1: Symbol", site)
        );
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

        Assert.Equal(["portTaskEvents", "portProcessEnd"], combined.Findings.Select(f => f.ActionId));
        Assert.All(combined.Findings, finding => Assert.Equal("Process", finding.Topic));
        Assert.Equal(
            [new UpgradeEvidence("App/A.cs", 1, "Symbol"), new UpgradeEvidence("App/B.cs", 2, "Handler")],
            combined.Findings[0].Evidence
        );
        Assert.Equal([new UpgradeEvidence("App/A.cs", 1, "Symbol")], combined.Findings[1].Evidence);
        Assert.Equal(["A.cs:1: Symbol", "B.cs:2: Handler", "A.cs:1: Symbol"], combined.Warnings);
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
        var action = Assert.Single(report.Findings);
        Assert.Equal("Maskinporten", action.Topic);
        Assert.Equal("removeClientOverride", action.ActionId);
        Assert.Equal(
            new UpgradeEvidence("App/Program.cs", 1, "ConfigureMaskinportenClient"),
            Assert.Single(action.Evidence)
        );
        Assert.DoesNotContain("private-", JsonSerializer.Serialize(action), StringComparison.Ordinal);
        var sites = Assert.IsType<RemovedApiSites>(action.Detail).Matches;
        Assert.Equal(2, sites.Count);
        Assert.All(sites, site => Assert.IsType<ApiUsage.ConfigurationSection>(site.Usage));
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

        var action = Assert.Single(result.Findings);
        Assert.Equal("updateShipmentInterfaces", action.ActionId);
        var sites = Assert.IsType<RemovedApiSites>(action.Detail).Matches;
        Assert.Contains(sites, site => site.Usage is ApiUsage.Invocation { ArgumentCount: 1 });
        Assert.Contains(sites, site => site.Usage is ApiUsage.Declaration { ParameterCount: 2 });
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

        var action = Assert.Single(result.Findings);
        Assert.Equal("replaceAuthorisation", action.ActionId);
        Assert.Equal("new SendCorrespondencePayload", Assert.Single(action.Evidence).Symbol);
        Assert.DoesNotContain("private-value", JsonSerializer.Serialize(action), StringComparison.Ordinal);
        var site = Assert.Single(Assert.IsType<RemovedApiSites>(action.Detail).Matches);
        var argument = Assert.IsType<ApiUsage.ConstructorArgument>(site.Usage);
        Assert.Equal("""GetToken("private-value")""", argument.Expression);
        Assert.Equal(
            """Letter.cs:1: new SendCorrespondencePayload(.., GetToken("private-value"))""",
            Assert.Single(result.Warnings)
        );
    }
}
