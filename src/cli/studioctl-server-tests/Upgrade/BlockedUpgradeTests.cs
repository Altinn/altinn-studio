using Altinn.Studio.Cli.Upgrade;
using Altinn.Studio.Common.AppTesting;
using Altinn.Studio.Common.Domain.App;
using Studioctl.Tests.Upgrade.v8Tov9;

namespace Studioctl.Tests.Upgrade;

public sealed class BlockedUpgradeTests
{
    [Theory]
    [InlineData("Input", true)]
    [InlineData("Header", false)]
    public async Task MissingTargetStillReportsActualSourceWorkWithoutClaimingChanges(string component, bool manual)
    {
        var files = TestApp
            .MinimalV8()
            .WithFile("NuGet.Config", "<configuration><packageSources><clear/></packageSources></configuration>")
            .WithFile(
                AppPaths.Project,
                """
                <Project Sdk="Microsoft.NET.Sdk.Web">
                  <PropertyGroup><TargetFramework>net11.0</TargetFramework></PropertyGroup>
                  <ItemGroup><PackageReference Include="Altinn.App.Api" Version="9.0.0-preview.10"/></ItemGroup>
                </Project>
                """
            )
            .WithFile(AppPaths.Program, "class Handler : IProcessTaskEnd { }")
            .WithFile(AppPaths.Metadata, BpmnBuilder.Metadata(BpmnBuilder.FormDataType("model", "Task_1", true)))
            .WithFile(
                AppPaths.Index,
                manual ? "<body><aside>Custom content</aside></body>" : """<html lang="nb"><body></body></html>"""
            )
            .WithFile(AppPaths.LayoutSets, """{"sets":[{"id":"form","tasks":["Task_1"],"dataType":"model"}]}""")
            .WithFile("App/ui/form/Settings.json", """{"pages":{"pdfLayoutName":"Print"}}""")
            .WithFile(
                "App/ui/form/layouts/Print.json",
                $$$"""{"data":{"layout":[{"id":"field","type":"{{{component}}}"}]}}"""
            );
        using var app = new TempAppFolder();
        app.WriteRepository(files);
        var token = TestContext.Current.CancellationToken;
        using var plan = await new UpgradeEngine().Plan(
            new UpgradeRequest(app.Root, UpgradeTarget.V9),
            cancellationToken: token
        );
        Assert.False(plan.CanApply);
        Assert.Empty(plan.Assessment.Changes);
        Assert.Contains(
            plan.Assessment.Findings,
            f => f.RuleId == "csharp.removedApis" && f.Severity == UpgradeSeverity.Manual
        );
        Assert.Equal(manual, plan.Assessment.Findings.Any(f => f.Code == "assets.reviewIndex"));
        Assert.Equal(manual, plan.Assessment.Findings.Any(f => f.Code == "pdf.reviewLayout"));
        if (manual)
        {
            var location = Assert.Single(
                Assert.Single(plan.Assessment.Findings, f => f.Code == "pdf.reviewLayout").Evidence
            );
            Assert.Equal(new PdfLayoutLocation("Task_1", "Print"), location.Pdf);
            Assert.Equal("App/ui/form/Settings.json", location.Path);
        }
        foreach (var path in files.Paths)
            Assert.Equal(files.ReadBytes(path), await File.ReadAllBytesAsync(Path.Join(app.Root, path), token));
    }

    [Theory]
    [InlineData("net10.0", UpgradeOutcome.Failed)]
    [InlineData("custom", UpgradeOutcome.Manual)]
    public async Task UnavailableTargetWithholdsEditsButKeepsMetadataAndProcessFindings(
        string framework,
        UpgradeOutcome expected
    )
    {
        // A v9 preview resume does not need a source compilation. The empty feed prevents
        // selecting a new package even if the development machine already has it cached.
        var files = TestApp
            .MinimalV8()
            .WithFile("NuGet.Config", "<configuration><packageSources><clear/></packageSources></configuration>")
            .WithFile(
                "App/App.csproj",
                $"""
                <Project Sdk="Microsoft.NET.Sdk.Web">
                  <PropertyGroup><TargetFramework>{framework}</TargetFramework></PropertyGroup>
                  <ItemGroup><PackageReference Include="Altinn.App.Api" Version="9.0.0-preview.10"/></ItemGroup>
                </Project>
                """
            )
            .WithFile(AppPaths.Metadata, """{"dataTypes":[{"id":"model","taskId":"Task_1"}]}""")
            .WithFile(
                AppPaths.Process,
                BpmnBuilder.Process(
                    BpmnBuilder.Task("Task_1", "custom"),
                    BpmnBuilder.ServiceTask("Task_Send", "eFormidling"),
                    BpmnBuilder.Task("Task_Wait", "feedback"),
                    BpmnBuilder.Flow("f1", "Task_Send", "Task_Wait")
                )
            )
            .WithFile("App/ui/Task_1/settings.json", "{}");
        using var app = new TempAppFolder();
        app.WriteRepository(files);
        var progress = new List<UpgradeProgress>();
        var token = TestContext.Current.CancellationToken;

        using var plan = await new UpgradeEngine().Plan(
            new UpgradeRequest(app.Root, UpgradeTarget.V9),
            progress.Add,
            token
        );

        Assert.Equal(expected, plan.Assessment.Outcome);
        Assert.True(plan.Assessment.MigrationBlocked);
        Assert.False(plan.CanApply);
        Assert.Null(plan.Assessment.CandidateDigest);
        Assert.Empty(plan.Assessment.Changes);
        Assert.Throws<InvalidOperationException>(() => plan.Apply(cancellationToken: token));
        var restore = Assert.Single(plan.Assessment.Checks, check => check.Name == "restore");
        Assert.Equal(UpgradeCheckStatus.Blocked, restore.Status);
        Assert.Equal(["project.framework"], restore.BlockedBy);
        var migration = Assert.Single(plan.Assessment.Checks, check => check.Name == "migration");
        Assert.Equal(UpgradeCheckStatus.Blocked, migration.Status);
        Assert.Equal(restore.BlockedBy, migration.BlockedBy);
        Assert.Contains("project.dockerfile", migration.BlockedRules);
        Assert.Contains("project.dependencies", migration.BlockedRules);
        Assert.Contains("app.dataTypeTaskIds", migration.BlockedRules);
        Assert.Contains("layouts.cleanup", migration.BlockedRules);
        Assert.DoesNotContain("app.customTaskTypes", migration.BlockedRules);
        Assert.DoesNotContain(
            progress.Where(p => p.State == UpgradeActivityState.Started),
            p => p.RuleId is "project.dockerfile" or "layouts.cleanup" or "project.dependencies"
        );

        if (expected == UpgradeOutcome.Failed)
        {
            var error = Assert.Single(plan.Assessment.Findings, f => f.RuleId == "project.framework");
            Assert.Equal(UpgradeSeverity.Error, error.Severity);
            Assert.Equal(UpgradeDisposition.Failed, error.Disposition);
            // SDKs may reject an empty source list or return an empty set of results.
            Assert.True(error.Code is "project.noCompatibleTarget" or "project.packageSearchFailed");
            var target = Assert.Single(error.Evidence).PackageTarget;
            Assert.NotNull(target);
            Assert.Equal(9, target.MajorVersion);
            Assert.Equal("9.0.0-preview.10", target.MinimumVersion);
            Assert.Equal(error.Code == "project.packageSearchFailed", target.ExitCode.HasValue);
        }

        var finding = Assert.Single(plan.Assessment.Findings, f => f.Code == "metadata.convertTaskId");
        Assert.Equal(UpgradeDisposition.Blocked, finding.Disposition);
        Assert.Equal("ALTINNAPP0603", Assert.Single(finding.Evidence).Binding?.DiagnosticId);
        Assert.Contains(
            plan.Assessment.Findings,
            f => f.RuleId == "app.appFileNameCase" && f.Severity == UpgradeSeverity.Manual
        );
        Assert.Contains(
            plan.Assessment.Findings,
            f => f.RuleId == "app.feedbackTasksBehindServiceTasks" && f.Severity == UpgradeSeverity.Manual
        );
        var process = Assert.Single(plan.Assessment.Steps, s => s.RuleId == "app.customTaskTypes");

        var processFinding = Assert.Single(process.Findings);
        Assert.Same(processFinding, Assert.Single(plan.Assessment.Findings, f => f.RuleId == process.RuleId));
        Assert.Equal("process.customTaskTypes", processFinding.Code);
        Assert.All(processFinding.Evidence, site => Assert.NotNull(site.Task));

        foreach (var path in files.Paths)
            Assert.Equal(files.ReadBytes(path), await File.ReadAllBytesAsync(Path.Join(app.Root, path), token));
    }

    [Theory]
    [InlineData("8.11.3", true)]
    [InlineData("8.*", false)]
    [InlineData("7.0.0", false)]
    [InlineData("$(Unknown)", false)]
    public async Task CentralVersionRequiresAnExactV8PinForReadOnlyAnalysis(string version, bool exactV8)
    {
        var files = TestApp
            .MinimalV8()
            .WithFile(
                "Directory.Packages.props",
                $"""
                <Project>
                  <PropertyGroup><ManagePackageVersionsCentrally>true</ManagePackageVersionsCentrally></PropertyGroup>
                  <ItemGroup><PackageVersion Include="Altinn.App.Api" Version="{version}"/></ItemGroup>
                </Project>
                """
            )
            .WithFile(
                "App/App.csproj",
                """
                <Project Sdk="Microsoft.NET.Sdk.Web">
                  <PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup>
                  <ItemGroup><PackageReference Include="Altinn.App.Api"/></ItemGroup>
                </Project>
                """
            )
            .WithFile(AppPaths.Metadata, """{"dataTypes":[{"id":"model","taskId":"Task_1"}]}""");
        using var app = new TempAppFolder();
        app.WriteRepository(files);
        var progress = new List<UpgradeProgress>();
        var token = TestContext.Current.CancellationToken;
        var engine = new UpgradeEngine((_, _, _) => Task.FromResult<UpgradeFinding?>(null));

        using var plan = await engine.Plan(new UpgradeRequest(app.Root, UpgradeTarget.V9), progress.Add, token);

        Assert.Equal(UpgradeOutcome.Unsupported, plan.Assessment.Outcome);
        Assert.False(plan.CanApply);
        Assert.Empty(plan.Assessment.Changes);
        Assert.Null(plan.Assessment.CandidateDigest);
        foreach (var path in files.Paths)
            Assert.Equal(files.ReadBytes(path), await File.ReadAllBytesAsync(Path.Join(app.Root, path), token));

        if (!exactV8)
        {
            Assert.Equal("project.unsupportedSource", plan.Assessment.Problem?.Code);
            Assert.Empty(plan.Assessment.Findings);
            return;
        }

        Assert.True(plan.Assessment.MigrationBlocked);
        Assert.Empty(plan.Error);
        var decision = Assert.Single(plan.Assessment.Findings, f => f.Code == "project.uneditableVersion");
        Assert.Equal(UpgradeSeverity.Manual, decision.Severity);
        Assert.Equal(UpgradeDisposition.Blocked, decision.Disposition);
        var evidence = Assert.Single(decision.Evidence);
        Assert.Equal("App/App.csproj", evidence.Path);
        Assert.Equal("Altinn.App.Api", evidence.PackageTarget?.PackageId);
        Assert.Equal(version, evidence.PackageTarget?.SourceVersion);
        Assert.Contains(
            plan.Assessment.Findings,
            f => f.Code == "metadata.convertTaskId" && f.Disposition == UpgradeDisposition.Blocked
        );
        Assert.Equal(
            ["analysis", "restore", "migration"],
            plan.Assessment.Checks.Where(c =>
                    c.Status == UpgradeCheckStatus.Blocked && c.BlockedBy.Contains("project.sourceVersion")
                )
                .Select(c => c.Name)
        );
        var migration = Assert.Single(plan.Assessment.Checks, c => c.Name == "migration");
        Assert.Contains("project.assemblyName", migration.BlockedRules);
        Assert.Contains("project.framework", migration.BlockedRules);
        Assert.DoesNotContain(
            progress.Where(p => p.State == UpgradeActivityState.Started),
            p => p.RuleId is "project.assemblyName" or "project.framework" or "project.dependencies"
        );
    }
}
