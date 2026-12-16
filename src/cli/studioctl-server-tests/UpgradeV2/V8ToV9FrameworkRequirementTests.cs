using Altinn.Studio.Cli.UpgradeV2;
using Altinn.Studio.Cli.UpgradeV2.V8ToV9;
using Altinn.Studio.Common.AppTesting;
using Altinn.Studio.Common.Domain.App;
using NuGet.Versioning;

namespace Studioctl.Tests.UpgradeV2;

public sealed class V8ToV9FrameworkRequirementTests
{
    private const string FrameworkId = "project.framework";

    private static readonly PublishedPackages _v9Packages = new([
        new PublishedPackage("Altinn.App.Api", [new PublishedVersion(NuGetVersion.Parse("9.0.0"), [])]),
        new PublishedPackage("Altinn.App.Core", [new PublishedVersion(NuGetVersion.Parse("9.0.0"), [])]),
    ]);

    [Fact]
    public void EveryEditingMigrationAfterFrameworkRequiresItAndChecksDoNot()
    {
        var migrations = new V8ToV9Upgrade().Migrations(UpgradeRun.Snapshot(TestApp.Empty()).Description);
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
        Assert.All(checks, migration => Assert.DoesNotContain(FrameworkId, migration.Requires));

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

        var snapshot = UpgradeRun.Snapshot(app).Given(V8Project.Value, null).Given(V9Packages.Value, _v9Packages);
        var migrations = new V8ToV9Upgrade().Migrations(snapshot.Description);
        var graph = MigrationGraph.Build(migrations);

        var run = await UpgradeRun.Of(snapshot, [.. migrations]);

        Assert.Equal(StepStatus.Manual, run.Step(FrameworkId).Status);
        Assert.Contains(run.Step(FrameworkId).Findings, f => f.Code == "project.nonliteralFramework");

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

        // First editor with no blocked earlier editor on overlapping patterns still runs and reports what it would change.
        Assert.Contains(run.Step("project.dockerfile").Findings, f => f.Code == "migration.notApplied");

        // ReadsSource checks still run and report their findings.
        var dataTypes = run.Step("app.dataTypes");
        Assert.Equal(StepStatus.Manual, dataTypes.Status);
        Assert.NotEmpty(dataTypes.Findings);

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

        var snapshot = UpgradeRun
            .Snapshot(app)
            .Given(V8Project.Value, null)
            .Given(V9Packages.Value, new PublishedPackages([]));
        var migrations = new V8ToV9Upgrade().Migrations(snapshot.Description);
        var graph = MigrationGraph.Build(migrations);

        var run = await UpgradeRun.Of(snapshot, [.. migrations]);

        Assert.Equal(StepStatus.Failed, run.Step(FrameworkId).Status);
        Assert.Contains(run.Step(FrameworkId).Findings, f => f.Code == "project.packageSearchFailed");

        Assert.Equal(snapshot.Paths.ToArray(), run.Result.Paths.ToArray());
        foreach (var path in snapshot.Paths)
            Assert.Equal(snapshot.Find(path)?.Content.Hash, run.Result.Find(path)?.Content.Hash);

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

        var snapshot = UpgradeRun.Snapshot(app).Given(V8Project.Value, null).Given(V9Packages.Value, _v9Packages);
        var migrations = new V8ToV9Upgrade().Migrations(snapshot.Description);

        var run = await UpgradeRun.Of(snapshot, [.. migrations]);

        Assert.Equal(StepStatus.Completed, run.Step(FrameworkId).Status);
        Assert.Equal(StepStatus.Completed, run.Step("project.dockerfile").Status);
        Assert.Equal(StepStatus.Completed, run.Step("project.swashbuckle").Status);
        Assert.Equal(StepStatus.Completed, run.Step("app.dataTypeTaskIds").Status);
        Assert.Contains("<TargetFramework>net11.0</TargetFramework>", run.Text(AppPaths.Project));
        Assert.Contains("""Include="Altinn.App.Api" Version="9.0.0" """, run.Text(AppPaths.Project).Trim());
        Assert.DoesNotContain("Swashbuckle.AspNetCore", run.Text(AppPaths.Project));
        Assert.Contains("sdk:11.0-alpine", run.Text(AppPaths.Dockerfile));
        Assert.Contains(""" "taskIds":["Task_1"]""".Trim(), run.Text(AppPaths.Metadata));
    }

    [Theory]
    [InlineData("<PackageReference Include=\"Altinn.App.Api\" Version=\"7.5.0\" />")]
    [InlineData("<PackageReference Include=\"Altinn.App.Api.Experimental\" Version=\"8.11.3-pr.1\" />")]
    [InlineData("<PackageReference Include=\"Custom.Wrapper.AltinnApps\" Version=\"1.0.0\" />")]
    [InlineData("")]
    public async Task UnsupportedSourceAppFailsAndLeavesEveryFileIncludingAssemblyNameUnchanged(string packageItems)
    {
        var app = TestApp
            .Empty()
            .WithFile(
                AppPaths.Project,
                $"""
                <Project Sdk="Microsoft.NET.Sdk.Web">
                  <PropertyGroup>
                    <TargetFramework>net8.0</TargetFramework>
                    <AssemblyName>Altinn.App</AssemblyName>
                  </PropertyGroup>
                  <ItemGroup>
                    {packageItems}
                    <PackageReference Include="Swashbuckle.AspNetCore" Version="6.5.0" />
                  </ItemGroup>
                </Project>
                """
            )
            .WithFile(
                AppPaths.Dockerfile,
                "FROM mcr.microsoft.com/dotnet/sdk:8.0-alpine AS build\nENTRYPOINT [\"dotnet\", \"Altinn.App.dll\"]\n"
            )
            .WithFile(AppPaths.Metadata, """{"id":"ttd/app","dataTypes":[{"id":"model","taskId":"Task_1"}]}""");

        var snapshot = UpgradeRun.Snapshot(app).Given(V8Project.Value, null).Given(V9Packages.Value, _v9Packages);
        var migrations = new V8ToV9Upgrade().Migrations(snapshot.Description);

        var run = await UpgradeRun.Of(snapshot, [.. migrations]);

        Assert.Equal(StepStatus.Failed, run.Step(FrameworkId).Status);
        Assert.Contains(
            run.Step(FrameworkId).Findings,
            f => f.Kind == FindingKind.Failed && f.Code == "project.unsupportedSource"
        );
        Assert.Equal(StepStatus.Blocked, run.Step("project.assemblyName").Status);
        Assert.Contains(FrameworkId, run.Step("project.assemblyName").BlockedBy);

        Assert.Equal(snapshot.Paths.ToArray(), run.Result.Paths.ToArray());
        foreach (var path in snapshot.Paths)
            Assert.Equal(snapshot.Find(path)?.Content.Hash, run.Result.Find(path)?.Content.Hash);
    }

    [Fact]
    public async Task UneditableCentralVersionBlocksAssemblyNameAndEditsWhileChecksStillReport()
    {
        var app = TestApp
            .Empty()
            .WithFile(
                AppPaths.PackagesPropsName,
                """
                <Project>
                  <PropertyGroup><ManagePackageVersionsCentrally>true</ManagePackageVersionsCentrally></PropertyGroup>
                  <ItemGroup><PackageVersion Include="Altinn.App.Api" Version="8.11.3" /></ItemGroup>
                </Project>
                """
            )
            .WithFile(
                AppPaths.Project,
                """
                <Project Sdk="Microsoft.NET.Sdk.Web">
                  <PropertyGroup>
                    <TargetFramework>net8.0</TargetFramework>
                    <AssemblyName>Altinn.App</AssemblyName>
                  </PropertyGroup>
                  <ItemGroup>
                    <PackageReference Include="Altinn.App.Api" />
                  </ItemGroup>
                </Project>
                """
            )
            .WithFile(
                AppPaths.Dockerfile,
                "FROM mcr.microsoft.com/dotnet/sdk:8.0-alpine AS build\nENTRYPOINT [\"dotnet\", \"Altinn.App.dll\"]\n"
            )
            .WithFile(
                AppPaths.Metadata,
                """{"id":"ttd/app","dataTypes":[{"id":"model","taskId":"Task_1"},{"id":123}]}"""
            );

        var snapshot = UpgradeRun.Snapshot(app).Given(V8Project.Value, null).Given(V9Packages.Value, _v9Packages);
        var migrations = new V8ToV9Upgrade().Migrations(snapshot.Description);

        var run = await UpgradeRun.Of(snapshot, [.. migrations]);

        Assert.Equal(StepStatus.Manual, run.Step(FrameworkId).Status);
        Assert.Contains(
            run.Step(FrameworkId).Findings,
            f => f.Kind == FindingKind.Manual && f.Code == "project.uneditableVersion"
        );
        Assert.Equal(StepStatus.Blocked, run.Step("project.assemblyName").Status);
        Assert.Contains(FrameworkId, run.Step("project.assemblyName").BlockedBy);
        Assert.Equal(StepStatus.Manual, run.Step("app.dataTypes").Status);

        Assert.Equal(snapshot.Paths.ToArray(), run.Result.Paths.ToArray());
        foreach (var path in snapshot.Paths)
            Assert.Equal(snapshot.Find(path)?.Content.Hash, run.Result.Find(path)?.Content.Hash);
    }
}
