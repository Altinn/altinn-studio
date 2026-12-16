using Altinn.Studio.Cli.Upgrade;
using Altinn.Studio.Cli.Upgrade.V8ToV9;
using Altinn.Studio.Common.AppTesting;
using Altinn.Studio.Common.Domain.App;

namespace Studioctl.Tests.Upgrade;

public sealed class V8ToV9VerifyTests
{
    private static AppDescription Describe(string? project)
    {
        var app = TestApp.Empty();
        if (project is not null)
            app = app.WithFile(AppPaths.Project, project);
        return UpgradeRun.Snapshot(app).Description;
    }

    private static AppDescription Packages(string api, string? core = null, bool reverse = false)
    {
        var a = $"""<PackageReference Include="Altinn.App.Api" version="{api}" />""";
        var b = core is null ? "" : $"""<PackageReference Include="altinn.app.core" Version="{core}" />""";
        return Describe($"<Project><ItemGroup>{(reverse ? b + a : a + b)}</ItemGroup></Project>");
    }

    [Theory]
    [InlineData("8.12.13", "9.0.0-preview.18", "9.0.0-preview.18", true)]
    [InlineData("8.12.13", "9.0.5", "9.0.5", true)]
    [InlineData("8.12.13", "9.0.7", "9.0.5", true)]
    [InlineData("8.12.13", "8.12.13", "9.0.5", false)]
    [InlineData("8.12.13", "9.0.5", "8.12.13", false)]
    [InlineData("8.12.13", "9.0.5", null, false)]
    [InlineData("8.12.13", "9.0.5", "10.0.0", false)]
    [InlineData("8.12.13", "9.0.0-preview.17", "9.0.0-preview.18", false)]
    [InlineData("8.12.13", "9.*", "9.0.5", false)]
    [InlineData("9.0.6", "9.0.5", "9.0.6", false)]
    [InlineData("9.0.6", "9.0.6", "9.0.7", true)]
    public void VerifiesEachAppLibraryPackageAndItsV9Floor(
        string sourceVersion,
        string api,
        string? core,
        bool accepted
    )
    {
        var before = Packages(sourceVersion, sourceVersion, reverse: false);
        var after = Packages(api, core, reverse: true);

        var problem = new V8ToV9Upgrade().VerifyProject(before, after);

        if (accepted)
        {
            Assert.Null(problem);
            return;
        }

        Assert.NotNull(problem);
        Assert.Equal((FindingKind.Failed, "project.packageTargetMismatch"), (problem.Kind, problem.Code));
        Assert.Equal(AppPath.Parse(AppPaths.Project), Assert.Single(problem.Evidence).Path);
    }

    [Fact]
    public void FailsWhenTheProjectFileWasRemovedOrMadeMalformed()
    {
        var before = Packages("8.12.13");
        var upgrade = new V8ToV9Upgrade();

        var removed = upgrade.VerifyProject(before, Describe(null));
        var malformed = upgrade.VerifyProject(before, Describe("<Project>"));

        Assert.NotNull(removed);
        Assert.Equal((FindingKind.Failed, "project.unreadable"), (removed.Kind, removed.Code));
        Assert.NotNull(malformed);
        Assert.Equal((FindingKind.Failed, "project.unreadable"), (malformed.Kind, malformed.Code));
    }

    [Fact]
    public void AllowsUnchangedV8PackagesWhenTheProjectStepLeftThemForManualFollowUp()
    {
        var before = Packages("8.12.13", "8.12.13");
        var after = Packages("8.12.13", "8.12.13");

        Assert.Null(new V8ToV9Upgrade().VerifyProject(before, after));
    }

    [Fact]
    public void FailsWhenAnAppLibraryProjectReferenceIsAddedAlongsidePackages()
    {
        var before = Packages("8.12.13");
        var after = Describe(
            """
            <Project>
              <ItemGroup>
                <PackageReference Include="Altinn.App.Api" Version="9.0.5" />
                <ProjectReference Include="../src/Altinn.App.Core/Altinn.App.Core.csproj" />
              </ItemGroup>
            </Project>
            """
        );

        var problem = new V8ToV9Upgrade().VerifyProject(before, after);

        Assert.NotNull(problem);
        Assert.Equal((FindingKind.Failed, "project.packageTargetMismatch"), (problem.Kind, problem.Code));
    }

    [Fact]
    public void AllowsAppsUsingProjectReferencesOrUneditableVersions()
    {
        var projectRef = Describe(
            """<Project><ItemGroup><ProjectReference Include="../src/Altinn.App.Api/Altinn.App.Api.csproj" /></ItemGroup></Project>"""
        );
        var propertyVersion = Describe(
            """<Project><ItemGroup><PackageReference Include="Altinn.App.Api" Version="$(AppVersion)" /></ItemGroup></Project>"""
        );
        var upgrade = new V8ToV9Upgrade();

        Assert.Null(upgrade.VerifyProject(projectRef, projectRef));
        Assert.Null(upgrade.VerifyProject(propertyVersion, propertyVersion));
    }
}
