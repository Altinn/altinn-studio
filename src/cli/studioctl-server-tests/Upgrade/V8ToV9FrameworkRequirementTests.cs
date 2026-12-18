using Altinn.Studio.Cli.Upgrade;
using Altinn.Studio.Cli.Upgrade.V8ToV9;
using Altinn.Studio.Common.AppTesting;
using Altinn.Studio.Common.Domain.App;

namespace Studioctl.Tests.Upgrade;

public sealed class V8ToV9FrameworkRequirementTests
{
    private const string FrameworkId = "project.framework";

    [Fact]
    public void EveryEditingMigrationAfterFrameworkRequiresItAndChecksDoNot()
    {
        var migrations = new V8ToV9Upgrade().Migrations();
        var graph = MigrationGraph.Build(migrations);

        var frameworkIndex = graph
            .Migrations.Select((m, index) => (m.Id, index))
            .Single(item => item.Id == FrameworkId)
            .index;

        Assert.Equal(0, frameworkIndex);
        Assert.DoesNotContain(FrameworkId, graph.Migrations[frameworkIndex].Requires);

        var after = graph.Migrations.Skip(frameworkIndex + 1).ToList();
        var editors = after.Where(m => m.Edits.Count > 0).ToList();
        var checks = after.Where(m => m.Edits.Count == 0).ToList();

        Assert.NotEmpty(editors);
        Assert.NotEmpty(checks);
        Assert.Contains(editors, migration => migration.Id == "project.assemblyName");
        Assert.All(editors, migration => Assert.Contains(FrameworkId, migration.Requires));
        // Only the check of what the C# migrations leave requires the framework, as they do.
        Assert.Equal(
            ["csharp.removedApis"],
            checks.Where(migration => migration.Requires.Contains(FrameworkId)).Select(migration => migration.Id)
        );

        var swashbuckle = migrations.Single(m => m.Id == "project.swashbuckle");
        Assert.Equal("No Swashbuckle.AspNetCore package reference", swashbuckle.CleanMessage);
    }

    [Fact]
    public async Task ManualProjectFrameworkBlocksAllFollowingEditsWhileChecksStillReport()
    {
        var app = TestApp
            .Empty()
            .WithFile(
                AppPaths.Project,
                """
                <Project Sdk="Microsoft.NET.Sdk.Web">
                  <PropertyGroup>
                    <TargetFramework>$(AppFramework)</TargetFramework>
                  </PropertyGroup>
                  <ItemGroup>
                    <PackageReference Include="Altinn.App.Api" Version="8.7.0" />
                    <PackageReference Include="Swashbuckle.AspNetCore" Version="6.5.0" />
                  </ItemGroup>
                </Project>
                """
            )
            .WithFile(AppPaths.Dockerfile, "FROM mcr.microsoft.com/dotnet/sdk:8.0-alpine AS build\n")
            .WithFile(
                AppPaths.Metadata,
                """{"id":"ttd/app","dataTypes":[{"id":"model","taskId":"Task_1"},{"id":123}]}"""
            )
            .WithFile("App/appsettings.json", """{"AppSettings":{"AppBasePath":"custom/","EnableOidc":true}}""")
            .WithFile("App/config/texts/Resource.nb.json", """{"language":"nb","resources":[]}""");

        var snapshot = V8App.WithoutProject(app).WithPackages(V8App.V9Published);
        var migrations = new V8ToV9Upgrade().Migrations();
        var graph = MigrationGraph.Build(migrations);

        var run = await UpgradeRun.Of(snapshot, [.. migrations]);

        Assert.Equal(StepStatus.Manual, run.Step(FrameworkId).Status);
        Assert.Contains(run.Step(FrameworkId).Findings, f => f.Code == "project.nonliteralFramework");

        AssertEditsBlocked(snapshot, graph, run);

        // First editor with no blocked earlier editor on overlapping patterns still runs and reports what it would change.
        Assert.Contains(run.Step("project.dockerfile").Findings, f => f.Code == "migration.notApplied");

        // ReadsSource checks still run and report their findings.
        Assert.NotEmpty(run.Step("app.dataTypes").Findings);

        var fileNameCase = run.Step("app.appFileNameCase");
        Assert.Equal(StepStatus.Manual, fileNameCase.Status);
        Assert.Contains(fileNameCase.Findings, f => f.Code == "app.fileNameCase");
    }

    [Fact]
    public async Task FailedProjectFrameworkWhenTargetUnavailableBlocksAllFollowingEdits()
    {
        var app = TestApp
            .Empty()
            .WithFile(
                AppPaths.Project,
                """
                <Project Sdk="Microsoft.NET.Sdk.Web">
                  <PropertyGroup><TargetFramework>net8.0</TargetFramework></PropertyGroup>
                  <ItemGroup><PackageReference Include="Altinn.App.Api" Version="8.7.0" /></ItemGroup>
                </Project>
                """
            )
            .WithFile(AppPaths.Dockerfile, "FROM mcr.microsoft.com/dotnet/sdk:8.0-alpine AS build\n")
            .WithFile(
                AppPaths.Metadata,
                """{"id":"ttd/app","dataTypes":[{"id":"model","taskId":"Task_1"},{"id":123}]}"""
            );

        var snapshot = V8App.WithoutProject(app).WithPackages(new PublishedPackages([]));
        var migrations = new V8ToV9Upgrade().Migrations();
        var graph = MigrationGraph.Build(migrations);

        var run = await UpgradeRun.Of(snapshot, [.. migrations]);

        Assert.Equal(StepStatus.Failed, run.Step(FrameworkId).Status);
        Assert.Contains(run.Step(FrameworkId).Findings, f => f.Code == "project.packageSearchFailed");

        AssertEditsBlocked(snapshot, graph, run);
    }

    private static void AssertEditsBlocked(AppSnapshot snapshot, MigrationGraph graph, UpgradeRun run)
    {
        // No file in the app is changed, created, or deleted.
        Assert.Equal(snapshot.Paths.ToArray(), run.Result.Paths.ToArray());
        foreach (var path in snapshot.Paths)
            Assert.Equal(snapshot.Find(path)?.Content.Hash, run.Result.Find(path)?.Content.Hash);

        // Every editing migration after project.framework is blocked by it.
        var frameworkIndex = graph
            .Migrations.Select((m, index) => (m.Id, index))
            .Single(item => item.Id == FrameworkId)
            .index;
        foreach (var editor in graph.Migrations.Skip(frameworkIndex + 1).Where(m => m.Edits.Count > 0))
        {
            var step = run.Step(editor.Id);
            Assert.Equal(StepStatus.Blocked, step.Status);
            Assert.Contains(FrameworkId, step.BlockedBy);
            Assert.Empty(step.ChangedFiles);
        }

        // The check of what the C# migrations leave waits with them.
        Assert.Equal(StepStatus.Blocked, run.Step("csharp.removedApis").Status);
        Assert.Contains(FrameworkId, run.Step("csharp.removedApis").BlockedBy);
        Assert.Equal(StepStatus.Manual, run.Step("app.dataTypes").Status);
    }

    [Fact]
    public async Task CompletedProjectFrameworkUpgradesTheAppAsBefore()
    {
        var app = TestApp
            .Empty()
            .WithFile(
                AppPaths.Project,
                """
                <Project Sdk="Microsoft.NET.Sdk.Web">
                  <PropertyGroup>
                    <TargetFramework>net8.0</TargetFramework>
                  </PropertyGroup>
                  <ItemGroup>
                    <PackageReference Include="Altinn.App.Api" Version="8.7.0" />
                    <PackageReference Include="Swashbuckle.AspNetCore" Version="6.5.0" />
                  </ItemGroup>
                </Project>
                """
            )
            .WithFile(AppPaths.Dockerfile, "FROM mcr.microsoft.com/dotnet/sdk:8.0-alpine AS build\n")
            .WithFile(AppPaths.Metadata, """{"id":"ttd/app","dataTypes":[{"id":"model","taskId":"Task_1"}]}""");

        var snapshot = V8App.WithoutProject(app).WithPackages(V8App.V9Published);
        var migrations = new V8ToV9Upgrade().Migrations();

        var run = await UpgradeRun.Of(snapshot, [.. migrations]);

        Assert.Equal(StepStatus.Completed, run.Step(FrameworkId).Status);
        Assert.Equal(StepStatus.Completed, run.Step("project.dockerfile").Status);
        Assert.Equal(StepStatus.Completed, run.Step("project.swashbuckle").Status);
        Assert.Equal(StepStatus.Completed, run.Step("app.dataTypeTaskIds").Status);
        Assert.Contains("<TargetFramework>net11.0</TargetFramework>", run.Text(AppPaths.Project));
        Assert.Contains("""Include="Altinn.App.Api" Version="9.0.0" """, run.Text(AppPaths.Project).Trim());
        Assert.DoesNotContain("Swashbuckle.AspNetCore", run.Text(AppPaths.Project));
        Assert.Contains("forms-app-dotnet-build:9-11.0", run.Text(AppPaths.Dockerfile));
        Assert.Contains(""" "taskIds":["Task_1"]""".Trim(), run.Text(AppPaths.Metadata));
    }
}
