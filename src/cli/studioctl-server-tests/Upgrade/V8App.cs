using Altinn.Studio.Cli.Upgrade;
using Altinn.Studio.Cli.Upgrade.Forms;
using Altinn.Studio.Cli.Upgrade.V8ToV9;
using Altinn.Studio.Common.AppTesting;
using Altinn.Studio.Common.Domain.App;
using NuGet.Versioning;

namespace Studioctl.Tests.Upgrade;

/// <summary>
/// What a test of the whole v8-to-v9 upgrade needs for the project to move: a project file on v8, and package sources
/// that publish v9. Later edits require the framework migration to succeed. Read-only checks can still report findings.
/// </summary>
internal static class V8App
{
    public static readonly PublishedPackages V9Published = new([
        new PublishedPackage("Altinn.App.Api", [new PublishedVersion(NuGetVersion.Parse("9.0.0"), [])]),
        new PublishedPackage("Altinn.App.Core", [new PublishedVersion(NuGetVersion.Parse("9.0.0"), [])]),
    ]);

    public static V9Packages PackagePlan(this AppSnapshot app, PublishedPackages packages)
    {
        var path = AppPath.Parse(AppPaths.Project);
        var file = app.Find(path);
        var project = file?.Content.Open(FormsAppFiles.Project) is ProjectFileDocument document
            ? ProjectFile.Read(document)
            : null;
        return V9Packages.Plan(file?.Path ?? path, project, packages);
    }

    public static AppSnapshot WithPackages(this AppSnapshot app, PublishedPackages? packages) =>
        app.Given(V9Packages.Value, packages is null ? null : app.PackagePlan(packages));

    public static TestApp WithV8Project(this TestApp app) =>
        app.WithFile(
            AppPaths.Project,
            """
            <Project Sdk="Microsoft.NET.Sdk.Web">
              <PropertyGroup>
                <TargetFramework>net8.0</TargetFramework>
              </PropertyGroup>
              <ItemGroup>
                <PackageReference Include="Altinn.App.Api" Version="8.7.0" />
              </ItemGroup>
            </Project>
            """
        );

    public static IMigration[] ThroughTaskFolders(IMigration[] pageEditors, params IMigration[] beforeMove) =>
        [
            new LayoutComponents(),
            new RuleConfigurations(),
            new OrganizationLookups(),
            new BindingNames(),
            .. pageEditors,
            new DeprecatedLayoutProperties(),
            new ConditionalRendering(),
            new DataProcessing(),
            .. beforeMove,
            new TaskFolders(),
        ];

    public static AppSnapshot Snapshot(TestApp app, bool compiled, Func<CSharpProject> project)
    {
        var snapshot = UpgradeRun.Snapshot(app);
        return compiled ? snapshot.WithAnalysis(V8Code.Analysis, project()) : snapshot;
    }

    public static AppSnapshot WithoutProject(TestApp app) => UpgradeRun.Snapshot(app).Given(V8Code.Analysis, null);

    /// <summary>The app as the upgrade reads it, with no loaded project and with v9 published.</summary>
    public static AppSnapshot Upgradable(TestApp app) => WithoutProject(app.WithV8Project()).WithPackages(V9Published);
}
