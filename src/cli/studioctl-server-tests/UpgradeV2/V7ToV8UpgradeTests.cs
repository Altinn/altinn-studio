using Altinn.Studio.Cli.UpgradeV2;
using Altinn.Studio.Cli.UpgradeV2.V7ToV8;
using Altinn.Studio.Common.AppTesting;
using Altinn.Studio.Common.Domain.App;

namespace Studioctl.Tests.UpgradeV2;

public sealed class V7ToV8UpgradeTests
{
    private const string Settings = "App/appsettings.json";
    private const string Docker = "FROM mcr.microsoft.com/dotnet/sdk:6.0-alpine AS build";
    private const string Bpmn = """
        <definitions xmlns="http://www.omg.org/spec/BPMN/20100524/MODEL" xmlns:altinn="http://altinn.no">
          <process><task id="form" altinn:tasktype="data" /></process>
        </definitions>
        """;

    private static TestApp Project(string items) =>
        TestApp
            .Empty()
            .WithFile(
                AppPaths.Project,
                $"""
                <Project Sdk="Microsoft.NET.Sdk.Web">
                  <PropertyGroup><TargetFramework>net6.0</TargetFramework><AppVersion>7.2.0</AppVersion></PropertyGroup>
                  <ItemGroup>{items}</ItemGroup>
                </Project>
                """
            );

    private static string Reference(string package, string? version) =>
        version is null ? "" : $"""<PackageReference Include="{package}" Version="{version}" />""";

    private static Task<UpgradePlan> Plan(AppFolder app) =>
        new UpgradeEngine().Plan(
            new UpgradeRequest(app.Root, new V7ToV8Upgrade()),
            token: TestContext.Current.CancellationToken
        );

    [Theory]
    [InlineData("Altinn.App.Api", "9.0.0", "Altinn.App.Core", null, true)]
    [InlineData("Altinn.App.Api", "8.8.0", "Altinn.App.Core", null, true)]
    [InlineData("Altinn.App.Api", "6.0.0", "Altinn.App.Core", null, true)]
    [InlineData("Altinn.App.Api", "7.2.0", "altinn.app.core", "9.0.0", true)]
    [InlineData("Altinn.App.Api", null, "Altinn.App.Core", "7.2.0", true)]
    [InlineData("Altinn.App.Api", "$(AppVersion)", "Altinn.App.Core", null, true)]
    [InlineData("altinn.app.api", "7.2.0", "altinn.app.core", "7.2.0", false)]
    [InlineData("Altinn.App.Api", "[8.7.0]", "Altinn.App.Core", "8.7.0", false)]
    public async Task UnsupportedVersionsAndMissingDockerfileLeaveNoChanges(
        string apiId,
        string? api,
        string coreId,
        string? core,
        bool unsupported
    )
    {
        var source = Project(Reference(apiId, api) + Reference(coreId, core))
            .WithFile(AppPaths.Process, Bpmn)
            .WithFile(Settings, "{}");
        var refusal = new V7ToV8Upgrade().Unsupported(UpgradeRun.Snapshot(source).Description);
        Assert.Equal(unsupported, refusal is not null);

        using var app = new AppFolder(source);
        var plan = await Plan(app);
        Assert.Equal(unsupported ? UpgradeOutcome.Unsupported : UpgradeOutcome.Failed, plan.Outcome);
        if (unsupported)
        {
            Assert.Contains("Altinn.App.Api", plan.Problem?.Message);
            Assert.Empty(plan.Steps);
        }
        else
            Assert.Contains(
                plan.Steps.SelectMany(s => s.Findings),
                f =>
                    f.Code == "checkout.missingDockerfile" && f.Message.Contains("Dockerfile", StringComparison.Ordinal)
            );
        Assert.False(plan.CanApply);
        Assert.Empty(plan.Changes);
        Assert.Equal(source.ReadText(AppPaths.Project), app.Text(AppPaths.Project));
    }

    [Theory]
    [InlineData("""<PackageReference Include="Altinn.App.Api"><Version>7.2.0</Version></PackageReference>""")]
    [InlineData("""<PackageReference Include="Altinn.App.Api"/>""")]
    [InlineData("""<PackageReference Update="Altinn.App.Api" Version="7.2.0"/>""")]
    [InlineData("""<PackageReference Include="Altinn.App.Api.Experimental" Version="7.2.0"/>""")]
    [InlineData("""<PackageReference Include="Altinn.App.Api" Version="7.*"/>""")]
    [InlineData("""<PackageReference Include="Altinn.App.Api" Version="[7.0,8.0)"/>""")]
    public void RequiresADirectVersionAttribute(string items)
    {
        var source = Project(items)
            .WithFile(
                "Directory.Packages.props",
                """
                <Project><PropertyGroup><ManagePackageVersionsCentrally>true</ManagePackageVersionsCentrally></PropertyGroup>
                <ItemGroup><PackageVersion Include="Altinn.App.Api" Version="7.2.0"/></ItemGroup></Project>
                """
            );
        Assert.NotNull(new V7ToV8Upgrade().Unsupported(UpgradeRun.Snapshot(source).Description));
    }

    [Theory]
    [InlineData("7.0.0")]
    [InlineData("7.0.0-preview.1")]
    [InlineData("8.0.0")]
    [InlineData("8.7.0-preview.1")]
    [InlineData("8.7.0")]
    public void AcceptsPinnedApiWithoutCoreAndIgnoresExperimentalPackages(string version)
    {
        var source = Project(
            Reference(" Altinn.App.Api ", version) + Reference("Altinn.App.Core.Experimental", "9.0.0")
        );
        Assert.Null(new V7ToV8Upgrade().Unsupported(UpgradeRun.Snapshot(source).Description));
    }

    [Theory]
    [InlineData("8.7.0", true)]
    [InlineData("[8.8.0]", true)]
    [InlineData("8.6.0", false)]
    [InlineData("8.*", false)]
    [InlineData("9.0.0", false)]
    [InlineData(null, false)]
    public void VerifiesEveryOriginalPackage(string? version, bool valid)
    {
        static AppDescription Description(string? core) =>
            UpgradeRun
                .Snapshot(Project(Reference("Altinn.App.Api", "8.7.0") + Reference("Altinn.App.Core", core)))
                .Description;
        Assert.Equal(valid, new V7ToV8Upgrade().Verify(Description("7.0.0"), Description(version)) is null);
    }

    [Theory]
    [InlineData(AppPaths.Project, "checkout.missingProject")]
    [InlineData(AppPaths.Process, "checkout.missingProcess")]
    [InlineData(Settings, "checkout.missingSettings")]
    public async Task MissingRequiredFileFailsThePlan(string missing, string code)
    {
        var source = missing == AppPaths.Project ? TestApp.Empty() : Project(Reference("Altinn.App.Api", "7.1.0"));
        if (missing != AppPaths.Process)
            source = source.WithFile(AppPaths.Process, Bpmn);
        if (missing != Settings)
            source = source.WithFile(Settings, "{}");
        using var app = new AppFolder(source.WithFile(AppPaths.Dockerfile, Docker));
        var plan = await Plan(app);
        Assert.Equal(UpgradeOutcome.Failed, plan.Outcome);
        Assert.Contains(plan.Steps.SelectMany(s => s.Findings), f => f.Code == code && f.Kind == FindingKind.Failed);
        Assert.False(plan.CanApply);
        Assert.Empty(plan.Changes);
    }

    internal static TestApp Source() =>
        Project(Reference("Altinn.App.Api", "7.2.0"))
            .WithFile(AppPaths.Dockerfile, Docker)
            .WithFile(AppPaths.Process, Bpmn)
            .WithFile(Settings, """{"AppSettings":{"RemoveHiddenDataPreview":true}}""");

    [Fact]
    public async Task PlansAndAppliesTheUpgradeOnce()
    {
        using var app = new AppFolder(Source());
        var plan = await Plan(app);
        Assert.Equal(UpgradeOutcome.Completed, plan.Outcome);
        Assert.Equal(
            [
                "csharp.analysis",
                "csharp.v7Interfaces",
                "csharp.v7Configure",
                "csharp.v7Gateway",
                "csharp.v7DataProcessor",
                "csharp.v7RowIds",
                "project.framework",
                "project.packageFloors",
                "project.dockerfile",
                "app.process",
                "app.settings",
            ],
            plan.Steps.Select(s => s.Id)
        );
        Assert.Equal(4, plan.Changes.Count);
        Assert.Equal(Docker, app.Text(AppPaths.Dockerfile));
        plan.Apply(token: TestContext.Current.CancellationToken);
        Assert.Contains("8.7.0", app.Text(AppPaths.Project));
        Assert.Contains("8.0-alpine", app.Text(AppPaths.Dockerfile));
        Assert.Contains("altinn:taskType", app.Text(AppPaths.Process));
        Assert.Contains("RequiredValidation", app.Text(Settings));
        var again = await Plan(app);
        Assert.Equal(UpgradeOutcome.Completed, again.Outcome);
        Assert.Empty(again.Changes);
    }
}
