using Altinn.Studio.Cli.Upgrade;
using Altinn.Studio.Cli.Upgrade.V7ToV8;
using Altinn.Studio.Common.AppTesting;
using Altinn.Studio.Common.Domain.App;
using static Studioctl.Tests.Upgrade.V7App;

namespace Studioctl.Tests.Upgrade;

public sealed class V7ToV8UpgradeTests
{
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
    [InlineData("Altinn.App.Api", "7.2.0", "Altinn.App.Core.Experimental", "9.0.0", true)]
    [InlineData("Altinn.App.Api", "7.2.0", "Altinn.App.Api.Experimental", "7.2.0", true)]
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
            .WithFile(AppPaths.Process, V7App.Bpmn)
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
    [InlineData("""<PackageReference Include="Altinn.App.Api.Experimental" Version="7.*"/>""")]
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
    public void AcceptsPinnedApiWithoutCore(string version)
    {
        var source = Project(Reference(" Altinn.App.Api ", version));
        Assert.Null(new V7ToV8Upgrade().Unsupported(UpgradeRun.Snapshot(source).Description));
    }

    [Fact]
    public async Task MovesExperimentalPackagesToRegularV8Packages()
    {
        var source = Project(
            Reference("altinn.app.api.experimental", "7.2.0-pr.1")
                + Reference("Altinn.App.Core.Experimental", "7.2.0-pr.1")
        );
        var before = UpgradeRun.Snapshot(source).Description;
        Assert.Null(new V7ToV8Upgrade().Unsupported(before));
        var run = await UpgradeRun.Of(source, new V8ProjectFramework());
        Assert.Contains(Reference("Altinn.App.Api", "8.7.0"), run.Text(AppPaths.Project));
        Assert.Contains(Reference("Altinn.App.Core", "8.7.0"), run.Text(AppPaths.Project));
        Assert.Null(V7ToV8Upgrade.VerifyProject(before, run.Result.Description));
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
        Assert.Equal(valid, V7ToV8Upgrade.VerifyProject(Description("7.0.0"), Description(version)) is null);
    }

    [Theory]
    [InlineData(AppPaths.Project, "checkout.missingProject")]
    [InlineData(AppPaths.Process, "checkout.missingProcess")]
    [InlineData(Settings, "checkout.missingSettings")]
    public async Task MissingRequiredFileFailsThePlan(string missing, string code)
    {
        var source = missing == AppPaths.Project ? TestApp.Empty() : Project(Reference("Altinn.App.Api", "7.1.0"));
        if (missing != AppPaths.Process)
            source = source.WithFile(AppPaths.Process, V7App.Bpmn);
        if (missing != Settings)
            source = source.WithFile(Settings, "{}");
        using var app = new AppFolder(source.WithFile(AppPaths.Dockerfile, Docker));
        var plan = await Plan(app);
        Assert.Equal(UpgradeOutcome.Failed, plan.Outcome);
        Assert.Contains(plan.Steps.SelectMany(s => s.Findings), f => f.Code == code && f.Kind == FindingKind.Failed);
        Assert.False(plan.CanApply);
        Assert.Empty(plan.Changes);
    }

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
