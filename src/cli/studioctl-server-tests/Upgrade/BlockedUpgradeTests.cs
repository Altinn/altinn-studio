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
        Assert.Empty(plan.Changes);
        Assert.Contains(plan.Findings, f => f.RuleId == "csharp.removedApis" && f.Kind == UpgradeFindingKind.Manual);
        Assert.Equal(manual, plan.Findings.Any(f => f.Code == "assets.reviewIndex"));
        Assert.Equal(manual, plan.Findings.Any(f => f.Code == "pdf.reviewLayout"));
        if (manual)
        {
            var pdfFinding = Assert.Single(plan.Findings, f => f.Code == "pdf.reviewLayout");
            Assert.Contains("'Print'", pdfFinding.Message, StringComparison.Ordinal);
            Assert.Contains("'Task_1'", pdfFinding.Message, StringComparison.Ordinal);
            var location = Assert.Single(pdfFinding.Evidence);
            Assert.Equal("App/ui/form/Settings.json", location.Path.Value);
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

        Assert.Equal(expected, plan.Outcome);
        Assert.True(plan.MigrationBlocked);
        Assert.False(plan.CanApply);
        Assert.Empty(plan.Changes);
        Assert.Throws<InvalidOperationException>(() => plan.Apply(cancellationToken: token));
        var blocked = plan
            .Events.Where(o =>
                o.State == UpgradeProgressState.Blocked && o.BlockedBy?.Contains("project.framework") == true
            )
            .Select(o => o.Id)
            .ToArray();
        Assert.Contains("project.dockerfile", blocked);
        Assert.Contains("project.dependencies", blocked);
        Assert.Contains("app.dataTypeTaskIds", blocked);
        Assert.Contains("layouts.cleanup", blocked);
        Assert.DoesNotContain("app.customTaskTypes", blocked);
        Assert.DoesNotContain(
            progress.Where(p => p.State == UpgradeProgressState.Started),
            p => p.Id is "project.dockerfile" or "layouts.cleanup" or "project.dependencies"
        );

        if (expected == UpgradeOutcome.Failed)
        {
            var error = Assert.Single(plan.Findings, f => f.RuleId == "project.framework");
            Assert.Equal(UpgradeFindingKind.Failed, error.Kind);
            // SDKs may reject an empty source list or return an empty set of results.
            Assert.True(error.Code is "project.noCompatibleTarget" or "project.packageSearchFailed");
            Assert.Equal("App/App.csproj", Assert.Single(error.Evidence).Path.Value);
        }

        var finding = Assert.Single(plan.Findings, f => f.Code == "metadata.convertTaskId");
        Assert.Equal(UpgradeFindingKind.Unchanged, finding.Kind);
        Assert.Contains(plan.Findings, f => f.RuleId == "app.appFileNameCase" && f.Kind == UpgradeFindingKind.Manual);
        Assert.Contains(
            plan.Findings,
            f => f.RuleId == "app.feedbackTasksBehindServiceTasks" && f.Kind == UpgradeFindingKind.Manual
        );
        var processFinding = Assert.Single(plan.Findings, f => f.RuleId == "app.customTaskTypes");
        Assert.Equal("process.customTaskTypes", processFinding.Code);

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

        Assert.Equal(UpgradeOutcome.Unsupported, plan.Outcome);
        Assert.False(plan.CanApply);
        Assert.Empty(plan.Changes);
        foreach (var path in files.Paths)
            Assert.Equal(files.ReadBytes(path), await File.ReadAllBytesAsync(Path.Join(app.Root, path), token));

        if (!exactV8)
        {
            Assert.Equal("project.unsupportedSource", plan.Problem?.Code);
            Assert.Empty(plan.Findings);
            return;
        }

        Assert.True(plan.MigrationBlocked);
        Assert.Empty(plan.Error);
        var decision = Assert.Single(plan.Findings, f => f.Code == "project.uneditableVersion");
        Assert.Equal(UpgradeFindingKind.Manual, decision.Kind);
        Assert.Equal("App/App.csproj", Assert.Single(decision.Evidence).Path.Value);
        Assert.Contains(
            plan.Findings,
            f => f.Code == "metadata.convertTaskId" && f.Kind == UpgradeFindingKind.Unchanged
        );
        var blocked = plan
            .Events.Where(o =>
                o.State == UpgradeProgressState.Blocked && o.BlockedBy?.Contains("project.sourceVersion") == true
            )
            .Select(o => o.Id)
            .ToArray();
        Assert.Contains("csharp.analysis", blocked);
        Assert.Contains("project.assemblyName", blocked);
        Assert.Contains("project.framework", blocked);
        Assert.Contains("project.dependencies", blocked);
        Assert.DoesNotContain(
            progress.Where(p => p.State == UpgradeProgressState.Started),
            p => p.Id is "project.assemblyName" or "project.framework" or "project.dependencies"
        );
    }
}
