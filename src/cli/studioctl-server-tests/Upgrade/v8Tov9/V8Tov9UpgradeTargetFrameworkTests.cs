using System.IO.Compression;
using System.Xml.Linq;
using Altinn.Studio.Cli.Upgrade;
using Altinn.Studio.Cli.Upgrade.v8Tov9;
using Altinn.Studio.Common.Domain;
using Altinn.Studio.StudioctlServer.Studioctl;

namespace Studioctl.Tests.Upgrade.v8Tov9;

/// <summary>Exercises the default service and full upgrade pipeline with an offline NuGet source.</summary>
public sealed class V8Tov9UpgradeTargetFrameworkTests : IDisposable
{
    private readonly TempAppFolder _app = new();

    public void Dispose() => _app.Dispose();

    private void WritePackageApp(string framework, string version = "9.0.0-preview.7")
    {
        _app.Write(
            "App.csproj",
            $"""
            <Project Sdk="Microsoft.NET.Sdk.Web">
              <PropertyGroup><TargetFramework>{framework}</TargetFramework></PropertyGroup>
              <ItemGroup>
                <PackageReference Include="Altinn.App.Api" Version="{version}" />
                <PackageReference Include="Altinn.App.Core" Version="{version}" />
              </ItemGroup>
            </Project>
            """
        );
        WriteOfflineSource();
        WritePackageVersion(version);
        WriteDockerfile(framework[3..] + "-alpine");
    }

    private void WriteSourceProjects()
    {
        foreach (var package in new[] { "Altinn.App.Api", "Altinn.App.Core" })
            _app.Write(
                $"../src/App/backend/src/{package}/{package}.csproj",
                "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><TargetFramework>net11.0</TargetFramework></PropertyGroup></Project>"
            );
    }

    private void WritePackageVersion(string version)
    {
        foreach (var package in new[] { "Altinn.App.Api", "Altinn.App.Core" })
            WritePackage(package, version);
    }

    private void WritePackage(string package, string version, string? apiDependency = null)
    {
        using var archive = ZipFile.Open(
            Path.Combine(_app.Root, "packages", package + "." + version + ".nupkg"),
            ZipArchiveMode.Create
        );
        using var writer = new StreamWriter(archive.CreateEntry(package + ".nuspec").Open());
        var dependency = apiDependency is null
            ? ""
            : $"<dependencies><dependency id=\"Altinn.App.Api\" version=\"{apiDependency}\" /></dependencies>";
        writer.Write(
            $"<package><metadata><id>{package}</id><version>{version}</version><authors>tests</authors><description>Offline fixture</description>{dependency}</metadata></package>"
        );
    }

    private void WriteOfflineSource()
    {
        var source = Path.Combine(_app.Root, "packages");
        Directory.CreateDirectory(source);
        new XDocument(
            new XElement(
                "configuration",
                new XElement(
                    "packageSources",
                    new XElement("clear"),
                    new XElement("add", new XAttribute("key", "fixture"), new XAttribute("value", source))
                ),
                new XElement(
                    "config",
                    new XElement(
                        "add",
                        new XAttribute("key", "globalPackagesFolder"),
                        new XAttribute("value", Path.Combine(_app.Root, "global-packages"))
                    )
                )
            )
        ).Save(Path.Combine(_app.Root, "NuGet.Config"));
    }

    private void WriteDockerfile(string tag) =>
        File.WriteAllText(
            Path.Combine(_app.Root, "Dockerfile"),
            $"FROM mcr.microsoft.com/dotnet/sdk:{tag} AS build\nFROM mcr.microsoft.com/dotnet/aspnet:{tag}\n"
        );

    private async Task<AppUpgradeResult> RunDefault(bool convertPackageReferences = false, string? studioRoot = null)
    {
        using var service = new AppUpgradeService();
        return await service.RunAsync(
            new AppUpgradeRequest(
                UpgradeKinds.V9,
                _app.Root,
                StudioRoot: studioRoot,
                ConvertPackageReferences: convertPackageReferences,
                AllowDirty: true,
                // The fixture's package source has no reference packs to build an app with.
                SkipBuildCheck: true
            ),
            TestContext.Current.CancellationToken
        );
    }

    [Fact]
    public async Task PlanningDoesNotPopulateAnAbsolutePackageCacheInTheCheckout()
    {
        WritePackageApp("net10.0");
        WritePackageVersion("9.0.0-preview.19");
        using var plan = await new UpgradeEngine().Plan(
            new UpgradeRequest(_app.Root, UpgradeTarget.V9),
            cancellationToken: TestContext.Current.CancellationToken
        );
        Assert.True(plan.CanApply, plan.Error);
        var framework = plan.Findings.Where(f => f.RuleId == "project.framework").ToArray();
        Assert.Equal(["project.packageFloor", "project.frameworkMoved"], framework.Select(f => f.Code));
        Assert.Equal(UpgradeFindingKind.Changed, framework[0].Kind);
        Assert.All(framework, finding => Assert.Equal("App/App.csproj", Assert.Single(finding.Evidence).Path));
        var docker = Assert.Single(plan.Findings, finding => finding.Code == "project.imageTagUpdated");
        Assert.Equal([1, 2], docker.Evidence.Select(site => site.Line));
        Assert.All(docker.Evidence, site => Assert.Equal("Dockerfile", site.Path));
        Assert.Contains(
            plan.Events,
            e =>
                e.Id == "project.dependencies"
                && e.State is UpgradeProgressState.Completed or UpgradeProgressState.Skipped
        );
        Assert.Contains(plan.Changes, c => c.Path == "App/App.csproj");
        Assert.DoesNotContain(plan.Changes, c => c.Path.Contains("packages", StringComparison.Ordinal));
        Assert.False(Directory.Exists(Path.Combine(_app.Root, "global-packages")));
        Assert.False(Directory.Exists(Path.Combine(_app.Root, "obj")));
        Assert.Contains("net10.0", _app.Read("App.csproj"), StringComparison.Ordinal);
    }

    private void WriteDependentProject() =>
        _app.Write(
            "../Tests/Tests.csproj",
            "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup><ItemGroup><ProjectReference Include=\"../App/App.csproj\" /></ItemGroup></Project>"
        );

    private Dictionary<string, string> Snapshot(params string[] files) =>
        files.ToDictionary(file => file, file => File.ReadAllText(Path.Combine(_app.Root, file)));

    private void AssertUnchanged(Dictionary<string, string> snapshot) =>
        Assert.All(snapshot, file => Assert.Equal(file.Value, File.ReadAllText(Path.Combine(_app.Root, file.Key))));

    private string FrameworkAndReferences() =>
        string.Join(
            "\n",
            XDocument
                .Load(Path.Combine(_app.Root, "App", "App.csproj"))
                .Descendants()
                .Where(element =>
                    element.Name.LocalName
                        is "TargetFramework"
                            or "TargetFrameworks"
                            or "PackageReference"
                            or "ProjectReference"
                )
                .Select(element => element.ToString(SaveOptions.DisableFormatting))
        );

    private string? Framework() =>
        XDocument
            .Load(Path.Combine(_app.Root, "App", "App.csproj"))
            .Descendants("TargetFramework")
            .SingleOrDefault()
            ?.Value;

    private static string Report(AppUpgradeResult result) =>
        string.Join(
            "\n",
            Endpoints.ProjectSteps(result).SelectMany(step => step.Messages.Select(message => message.Text))
        ) + result.Error;

    [Fact]
    public async Task DefaultUpgrade_InheritedSourceReferencesMoveToNet11()
    {
        _app.WriteSourceApp();
        _app.Write(
            "App.csproj",
            """
            <Project Sdk="Microsoft.NET.Sdk.Web">
              <PropertyGroup><TargetFramework>net10.0</TargetFramework><ImplicitUsings>enable</ImplicitUsings></PropertyGroup>
              <ItemGroup><Using Include="Altinn.App.Core.Features" /></ItemGroup>
            </Project>
            """
        );
        WriteOfflineSource();
        WriteDockerfile("10.0-alpine");
        _app.Write(
            "Directory.Build.props",
            """
            <Project><ItemGroup><ProjectReference Include="$(MSBuildThisFileDirectory)../Library/Altinn.App.Api.csproj" /></ItemGroup></Project>
            """
        );
        var props = Snapshot("App/Directory.Build.props");
        WriteDependentProject();

        var result = await RunDefault();

        Assert.Equal(0, result.ExitCode);
        Assert.Equal("net11.0", Framework());
        Assert.Contains(
            "sdk:11.0-alpine",
            await File.ReadAllTextAsync(Path.Combine(_app.Root, "Dockerfile"), TestContext.Current.CancellationToken),
            StringComparison.Ordinal
        );
        Assert.Contains(
            "aspnet:11.0-alpine",
            await File.ReadAllTextAsync(Path.Combine(_app.Root, "Dockerfile"), TestContext.Current.CancellationToken),
            StringComparison.Ordinal
        );
        Assert.DoesNotContain("PackageReference", _app.Read("App.csproj"), StringComparison.Ordinal);
        Assert.Equal(
            "net11.0",
            XDocument
                .Load(Path.Combine(_app.Root, "Tests", "Tests.csproj"))
                .Descendants("TargetFramework")
                .Single()
                .Value
        );
        AssertUnchanged(props);
    }

    private Dictionary<string, string?> PackageVersions() =>
        XDocument
            .Load(Path.Combine(_app.Root, "App", "App.csproj"))
            .Descendants("PackageReference")
            .ToDictionary(
                reference => reference.Attribute("Include")?.Value ?? "",
                reference => reference.Attribute("Version")?.Value
            );

    [Fact]
    public async Task DefaultUpgrade_MovesPullRequestBuildsToTheReleasedPackages()
    {
        const string prBuild = "8.12.17-pr.6845.fiks.e2930d84";
        _app.Write(
            "App.csproj",
            $"""
            <Project Sdk="Microsoft.NET.Sdk.Web">
              <PropertyGroup><TargetFramework>net8.0</TargetFramework></PropertyGroup>
              <ItemGroup>
                <PackageReference Include="Altinn.App.Api.Experimental" Version="{prBuild}" />
                <PackageReference Include="Altinn.App.Core.Experimental" Version="{prBuild}" />
                <PackageReference Include="Altinn.App.Clients.Fiks.Experimental" Version="{prBuild}" />
              </ItemGroup>
            </Project>
            """
        );
        WriteOfflineSource();
        WriteDockerfile("8.0-alpine");
        foreach (var package in new[] { "Altinn.App.Api", "Altinn.App.Core", "Altinn.App.Clients.Fiks" })
            WritePackage(package, "9.0.0-preview.19");

        var result = await RunDefault();

        Assert.True(result.ExitCode == 0, Report(result));
        Assert.Equal(
            new Dictionary<string, string?>
            {
                ["Altinn.App.Api"] = "9.0.0-preview.19",
                ["Altinn.App.Core"] = "9.0.0-preview.19",
                ["Altinn.App.Clients.Fiks"] = "9.0.0-preview.19",
            },
            PackageVersions()
        );
        Assert.Equal("net11.0", Framework());
        Assert.Contains(
            $"Altinn.App.Clients.Fiks.Experimental {prBuild} is a pull request build. Replaced it with the released "
                + "Altinn.App.Clients.Fiks 9.0.0-preview.19",
            Report(result),
            StringComparison.Ordinal
        );
    }

    [Fact]
    public async Task DefaultUpgrade_MovesAFiksClientLeftOnV8WithApiAndCore()
    {
        _app.Write(
            "App.csproj",
            """
            <Project Sdk="Microsoft.NET.Sdk.Web">
              <PropertyGroup><TargetFramework>net11.0</TargetFramework></PropertyGroup>
              <ItemGroup>
                <PackageReference Include="Altinn.App.Api" Version="9.0.0-preview.18" />
                <PackageReference Include="Altinn.App.Core" Version="9.0.0-preview.18" />
                <PackageReference Include="Altinn.App.Clients.Fiks" Version="8.12.19" />
              </ItemGroup>
            </Project>
            """
        );
        WriteOfflineSource();
        WriteDockerfile("11.0-alpine");
        WritePackageVersion("9.0.0-preview.18");
        WritePackage("Altinn.App.Clients.Fiks", "8.12.19");
        foreach (var package in new[] { "Altinn.App.Api", "Altinn.App.Core", "Altinn.App.Clients.Fiks" })
            WritePackage(package, "9.0.0-preview.19");
        // A later Api and Core without a Fiks client of the same version is not a target.
        WritePackageVersion("9.0.0-preview.20");

        var result = await RunDefault();

        Assert.True(result.ExitCode == 0, Report(result));
        Assert.Equal(
            new Dictionary<string, string?>
            {
                ["Altinn.App.Api"] = "9.0.0-preview.19",
                ["Altinn.App.Core"] = "9.0.0-preview.19",
                ["Altinn.App.Clients.Fiks"] = "9.0.0-preview.19",
            },
            PackageVersions()
        );
    }

    [Theory]
    [InlineData("net8.0", "8.11.3")]
    [InlineData("net10.0", "9.0.0-preview.18")]
    public async Task DefaultUpgrade_FreshAndResumedAppsGetTheLatestPackagesAndNet11(
        string framework,
        string apiVersion
    )
    {
        WritePackageApp(framework, apiVersion);
        WritePackageVersion("9.0.0-preview.19");

        var result = await RunDefault();

        Assert.Equal(0, result.ExitCode);
        Assert.Equal("net11.0", Framework());
        Assert.All(
            XDocument.Load(Path.Combine(_app.Root, "App", "App.csproj")).Descendants("PackageReference"),
            reference => Assert.Equal("9.0.0-preview.19", reference.Attribute("Version")?.Value)
        );
        Assert.Contains(
            "sdk:11.0-alpine",
            await File.ReadAllTextAsync(Path.Combine(_app.Root, "Dockerfile"), TestContext.Current.CancellationToken),
            StringComparison.Ordinal
        );
        var steps = result.Steps;
        if (apiVersion.StartsWith("9.", StringComparison.Ordinal))
            Assert.DoesNotContain(steps, step => step.RuleId == "csharp.analysis");
        else
            Assert.Contains(steps, step => step.RuleId == "csharp.analysis");
    }

    [Theory]
    [InlineData("net8.0", "8.11.3")]
    [InlineData("net10.0", "9.0.0-preview.7")]
    [InlineData("net11.0", "9.0.0-preview.17")]
    public async Task DefaultUpgrade_UnavailableCompatiblePackagesPreserveFrameworkAndVersions(
        string framework,
        string apiVersion
    )
    {
        WritePackageApp(framework, apiVersion);
        var dockerfile = await File.ReadAllTextAsync(
            Path.Combine(_app.Root, "Dockerfile"),
            TestContext.Current.CancellationToken
        );

        var result = await RunDefault();

        Assert.Equal(1, result.ExitCode);
        Assert.Equal(framework, Framework());
        Assert.Equal(
            dockerfile,
            await File.ReadAllTextAsync(Path.Combine(_app.Root, "Dockerfile"), TestContext.Current.CancellationToken)
        );
        Assert.All(
            XDocument.Load(Path.Combine(_app.Root, "App", "App.csproj")).Descendants("PackageReference"),
            reference => Assert.Equal(apiVersion, reference.Attribute("Version")?.Value)
        );
        Assert.Contains("at least 9.0.0-preview.18", Report(result), StringComparison.Ordinal);
    }

    [Fact]
    public async Task UnresolvedDependencyKeepsManualWorkAndIndependentEditsButDoesNotPinSchemas()
    {
        WritePackageApp("net10.0", "9.0.0-preview.19");
        var file = Path.Join(_app.Root, "App/App.csproj");
        var project = XDocument.Load(file);
        project
            .Descendants("ItemGroup")
            .Single()
            .Add(
                new XElement(
                    "PackageReference",
                    new XAttribute("Include", "Missing.Library"),
                    new XAttribute("Version", "1.0.0")
                )
            );
        project.Save(file);
        const string schema = """{"$schema":"https://altinncdn.no/schemas/json/layout/layout.schema.v1.json"}""";
        _app.Write("schema.json", schema);
        _app.Write("config/applicationmetadata.json", """{"dataTypes":[{"id":"model","taskId":"one"}]}""");

        var result = await RunDefault();

        Assert.Equal(3, result.ExitCode);
        Assert.Equal("net11.0", Framework());
        Assert.Contains("\"taskIds\"", _app.Read("config/applicationmetadata.json"), StringComparison.Ordinal);
        Assert.Equal(schema, _app.Read("schema.json"));
        var restore = Endpoints.ToStepResponse(
            Assert.Single(result.Steps, step => step.RuleId == "project.dependencies"),
            result.Paths
        );
        Assert.Contains(restore.Messages, message => message.Status == "TODO");
        Assert.Contains(result.Steps, step => step.RuleId == "app.dataTypeTaskIds");
        Assert.Contains("Kept schema references", Report(result), StringComparison.Ordinal);
    }

    [Fact]
    public async Task SchemaVersionComesFromTheRestoredApiEvenWhenTheProjectDeclaresTheSelectedFloor()
    {
        const string floor = "9.0.0-preview.18";
        const string resolved = "9.0.0-preview.19";
        WritePackageApp("net10.0", floor);
        WritePackage("Altinn.App.Api", resolved);
        _app.Write(
            "Directory.Build.targets",
            $"""<Project><ItemGroup><PackageReference Update="Altinn.App.Api" Version="{resolved}" /></ItemGroup></Project>"""
        );
        _app.Write("schema.json", """{"$schema":"https://altinncdn.no/schemas/json/layout/layout.schema.v1.json"}""");
        using var plan = await new UpgradeEngine().Plan(
            new UpgradeRequest(_app.Root, UpgradeTarget.V9),
            cancellationToken: TestContext.Current.CancellationToken
        );

        Assert.True(plan.CanApply, plan.Error);
        Assert.Contains(
            plan.Events,
            e =>
                e.Id == "project.dependencies"
                && e.State is UpgradeProgressState.Completed or UpgradeProgressState.Skipped
        );
        plan.Apply(cancellationToken: TestContext.Current.CancellationToken);
        Assert.Contains($"/app-dist/{resolved}/", _app.Read("schema.json"));
        Assert.Contains($"Version=\"{floor}\"", _app.Read("App.csproj"));
    }

    [Fact]
    public async Task SuccessfulRestoreWithoutAnApiPackageDoesNotAuthorizeASchemaEdit()
    {
        WritePackageApp("net10.0", "9.0.0-preview.18");
        _app.Write(
            "Directory.Build.targets",
            """<Project><ItemGroup><PackageReference Remove="Altinn.App.Api" /></ItemGroup></Project>"""
        );
        const string schema = """{"$schema":"https://altinncdn.no/schemas/json/layout/layout.schema.v1.json"}""";
        _app.Write("schema.json", schema);

        using var plan = await new UpgradeEngine().Plan(
            new UpgradeRequest(_app.Root, UpgradeTarget.V9),
            cancellationToken: TestContext.Current.CancellationToken
        );

        Assert.True(plan.CanApply, plan.Error);
        Assert.Contains(
            plan.Events,
            e =>
                e.Id == "project.dependencies"
                && e.State is UpgradeProgressState.Completed or UpgradeProgressState.Skipped
        );
        Assert.Contains(plan.Findings, f => f.Code == "schema.noVersion" && f.Kind == UpgradeFindingKind.Warning);
        plan.Apply(cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal("net11.0", Framework());
        Assert.Equal(schema, _app.Read("schema.json"));
    }

    [Fact]
    public async Task ADependencyDiagnosticCannotChooseTheNextAppMajor()
    {
        const string target = "9.0.0-preview.18";
        WritePackageApp("net10.0", target);
        WritePackage("Altinn.App.Api", "10.0.0");
        WritePackage("Fixture.Extension", "1.0.0", apiDependency: "10.0.0");
        var path = Path.Combine(_app.Root, "App", "App.csproj");
        var project = XDocument.Load(path);
        project
            .Descendants("ItemGroup")
            .Single()
            .Add(
                new XElement(
                    "PackageReference",
                    new XAttribute("Include", "Fixture.Extension"),
                    new XAttribute("Version", "1.0.0")
                )
            );
        project.Save(path);

        var result = await RunDefault();

        Assert.Equal(3, result.ExitCode);
        var remaining = Assert.Single(result.Findings, finding => finding.Code == "project.remainingDowngrades");
        Assert.True(remaining.RequiresManualWork);
        Assert.Equal("App/App.csproj", Assert.Single(remaining.Evidence).Path);
        Assert.Contains("Package downgrades remain", remaining.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(result.Findings, finding => finding.Code == "project.packageRaised");
        Assert.Contains($"Include=\"Altinn.App.Api\" Version=\"{target}\"", _app.Read("App.csproj"));
    }

    [Fact]
    public async Task DefaultUpgrade_PreservesAnExactPinOfTheLatestVersionAndUsesItsSchemaVersionOnRerun()
    {
        const string version = "[9.0.0-preview.19]";
        const string schemaVersion = "9.0.0-preview.19";
        WritePackageApp("net10.0", schemaVersion);
        var projectPath = Path.Combine(_app.Root, "App", "App.csproj");
        var project = XDocument.Load(projectPath);
        foreach (var reference in project.Descendants("PackageReference"))
            reference.SetAttributeValue("Version", version);
        project.Save(projectPath);
        _app.Write("schema.json", "{\"$schema\":\"https://altinncdn.no/schemas/json/layout/layout.schema.v1.json\"}");

        var result = await RunDefault();
        var second = await RunDefault();

        Assert.Equal(0, result.ExitCode);
        Assert.Equal(0, second.ExitCode);
        var check = Assert.Single(second.Findings, finding => finding.Code == "project.packageFloor");
        Assert.Equal(UpgradeFindingKind.Checked, check.Kind);
        Assert.Equal("net11.0", Framework());
        Assert.All(
            XDocument.Load(projectPath).Descendants("PackageReference"),
            reference => Assert.Equal(version, reference.Attribute("Version")?.Value)
        );
        Assert.Contains(
            $"https://altinn.studio/designer/app-dist/{schemaVersion}/schemas/json/layout/layout.schema.v1.json",
            _app.Read("schema.json"),
            StringComparison.Ordinal
        );
    }

    [Theory]
    [InlineData(false, 0)]
    [InlineData(true, 3)]
    public async Task DefaultUpgrade_UsesTheApiPinAfterRepairingDependencyFloors(
        bool manualDockerfile,
        int expectedExitCode
    )
    {
        WritePackageApp("net10.0", "9.0.0-preview.18");
        WritePackage("Altinn.App.Api", "9.0.0-preview.19");
        WritePackage("Fixture.Extension", "1.0.0", apiDependency: "9.0.0-preview.19");
        var projectPath = Path.Combine(_app.Root, "App", "App.csproj");
        var project = XDocument.Load(projectPath);
        Assert
            .IsType<XElement>(project.Root)
            .Add(
                new XElement(
                    "ItemGroup",
                    new XElement(
                        "PackageReference",
                        new XAttribute("Include", "Fixture.Extension"),
                        new XAttribute("Version", "1.0.0")
                    )
                )
            );
        project.Save(projectPath);
        _app.Write("schema.json", "{\"$schema\":\"https://altinncdn.no/schemas/json/layout/layout.schema.v1.json\"}");
        if (manualDockerfile)
            await File.WriteAllTextAsync(
                Path.Combine(_app.Root, "Dockerfile"),
                "FROM custom/dotnet:10.0\n",
                TestContext.Current.CancellationToken
            );

        var result = await RunDefault();

        Assert.Equal(expectedExitCode, result.ExitCode);
        var repaired = Assert.Single(result.Findings, finding => finding.Code == "project.packageRaised");
        Assert.Equal(UpgradeFindingKind.Warning, repaired.Kind);
        Assert.Equal("App/App.csproj", Assert.Single(repaired.Evidence).Path);
        if (manualDockerfile)
            Assert.Contains(
                result.Findings,
                finding => finding.Code == "project.noDotnetImage" && finding.RequiresManualWork
            );
        Assert.Equal(
            "9.0.0-preview.19",
            XDocument
                .Load(projectPath)
                .Descendants("PackageReference")
                .Single(reference => reference.Attribute("Include")?.Value == "Altinn.App.Api")
                .Attribute("Version")
                ?.Value
        );
        Assert.Contains(
            "https://altinn.studio/designer/app-dist/9.0.0-preview.19/schemas/json/layout/layout.schema.v1.json",
            _app.Read("schema.json"),
            StringComparison.Ordinal
        );
    }

    [Fact]
    public async Task AReferencedProjectsDowngradeCannotBeFixedByChangingTheAppProject()
    {
        WriteOfflineSource();
        WritePackage("Altinn.App.Api", "9.0.0-preview.18");
        WritePackage("Altinn.App.Api", "9.0.0-preview.19");
        WritePackage("Fixture.Extension", "1.0.0", apiDependency: "9.0.0-preview.19");
        var project = _app.Write(
            "App.csproj",
            """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup>
              <ItemGroup><ProjectReference Include="../Library/Library.csproj" /></ItemGroup>
            </Project>
            """
        );
        _app.Write(
            "../Library/Library.csproj",
            """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup><TargetFramework>net10.0</TargetFramework><WarningsAsErrors>NU1605</WarningsAsErrors></PropertyGroup>
              <ItemGroup>
                <PackageReference Include="Altinn.App.Api" Version="9.0.0-preview.18" />
                <PackageReference Include="Fixture.Extension" Version="1.0.0" />
              </ItemGroup>
            </Project>
            """
        );
        var before = _app.Read("App.csproj");

        var (result, api, restored) = await new NuGetDowngradeResolver(
            new PackageTarget.Available(SemanticVersion.Parse("9.0.0-preview.18"))
        ).Resolve(
            _app.Root,
            project,
            TempAppFolder.DirectEdits,
            (_, _, _) => { },
            TestContext.Current.CancellationToken
        );

        Assert.Null(api);
        Assert.False(restored);
        Assert.True(result.RequiresManualFollowUp);
        Assert.Equal(before, _app.Read("App.csproj"));
        Assert.Equal(["project.addPackage", "project.restoreFailed"], result.Findings.Select(f => f.Code));
        Assert.All(result.Findings, f => Assert.True(f.RequiresManualWork));
        Assert.Contains("Altinn.App.Api", result.Findings[0].Message, StringComparison.Ordinal);
        Assert.Contains("9.0.0-preview.19", result.Findings[0].Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task DefaultUpgrade_AmbiguousVersionRefusalPreservesProjectAndCompanionFiles()
    {
        WritePackageApp("net10.0", "9.0.0-preview.17");
        var projectPath = Path.Combine(_app.Root, "App", "App.csproj");
        var project = XDocument.Load(projectPath);
        project
            .Descendants("PackageReference")
            .Single(reference => reference.Attribute("Include")?.Value == "Altinn.App.Api")
            .SetAttributeValue("Version", "9.*");
        project.Save(projectPath);
        WriteDependentProject();
        _app.Write("schema.json", "{\"$schema\":\"https://altinncdn.no/schemas/json/layout/layout.schema.v1.json\"}");
        var declarations = FrameworkAndReferences();
        var companions = Snapshot("Dockerfile", "Tests/Tests.csproj", "App/schema.json");

        var result = await RunDefault();

        Assert.Equal(3, result.ExitCode);
        Assert.Equal(declarations, FrameworkAndReferences());
        AssertUnchanged(companions);
        var decision = Assert.Single(result.Findings, finding => finding.Code == "project.ambiguousVersions");
        Assert.True(decision.RequiresManualWork);
        Assert.Equal("App/App.csproj", Assert.Single(decision.Evidence).Path);
        Assert.Contains("9.0.0-preview.18", decision.Message, StringComparison.Ordinal);
        Assert.Contains("floating or ranged Altinn.App v9 versions", Report(result), StringComparison.Ordinal);
    }

    [Fact]
    public async Task DefaultUpgrade_ConditionalFrameworkRefusalPreservesProjectAndCompanionFiles()
    {
        WritePackageApp("net10.0", "9.0.0-preview.8");
        var projectPath = Path.Combine(_app.Root, "App", "App.csproj");
        var project = XDocument.Load(projectPath);
        Assert
            .IsType<XElement>(project.Descendants("TargetFramework").Single().Parent)
            .SetAttributeValue("Condition", "'$(Configuration)' == 'Debug'");
        project.Save(projectPath);
        WriteDependentProject();
        _app.Write("schema.json", "{\"$schema\":\"https://altinncdn.no/schemas/json/layout/layout.schema.v1.json\"}");
        var declarations = FrameworkAndReferences();
        var companions = Snapshot("Dockerfile", "Tests/Tests.csproj", "App/schema.json");

        var result = await RunDefault();

        Assert.Equal(3, result.ExitCode);
        Assert.Equal(declarations, FrameworkAndReferences());
        AssertUnchanged(companions);
        var framework = Assert.Single(result.Findings, finding => finding.Code == "project.frameworkDeclaration");
        Assert.True(framework.RequiresManualWork);
        Assert.Contains("net11.0", framework.Message, StringComparison.Ordinal);
        Assert.Contains("manually before updating", Report(result), StringComparison.Ordinal);
    }

    [Fact]
    public async Task DefaultUpgrade_SourceRootOutsideTheAppPreservesProjectAndCompanionFiles()
    {
        WritePackageApp("net10.0");
        using var other = new TempAppFolder();
        Directory.CreateDirectory(Path.Combine(other.Root, "src", "App"));
        WriteDependentProject();
        var declarations = FrameworkAndReferences();
        var companions = Snapshot("Dockerfile", "Tests/Tests.csproj");

        var result = await RunDefault(convertPackageReferences: true, studioRoot: other.Root);

        Assert.Equal(1, result.ExitCode);
        Assert.Equal(declarations, FrameworkAndReferences());
        AssertUnchanged(companions);
        var failure = Assert.Single(result.Findings, finding => finding.Code == "project.outsideStudioRoot");
        Assert.True(failure.IsFailure);
        Assert.Equal("App/App.csproj", Assert.Single(failure.Evidence).Path);
    }

    [Fact]
    public async Task DefaultUpgrade_MissingSourceProjectIdentifiesThePackageAndRetainsItsReference()
    {
        WritePackageApp("net10.0");
        WriteSourceProjects();
        File.Delete(Path.Combine(_app.Root, "src/App/backend/src/Altinn.App.Api/Altinn.App.Api.csproj"));
        var original = _app.Read("App.csproj");

        var result = await RunDefault(convertPackageReferences: true, studioRoot: _app.Root);

        Assert.Equal(1, result.ExitCode);
        Assert.Equal(original, _app.Read("App.csproj"));
        var failure = Assert.Single(result.Findings, finding => finding.Code == "project.sourceProjectMissing");
        Assert.Contains("Altinn.App.Api.csproj", failure.Message, StringComparison.Ordinal);
        Assert.Contains("Cannot convert Altinn.App.Api safely.", Report(result), StringComparison.Ordinal);
    }

    [Fact]
    public async Task DefaultUpgrade_SourceConversionMovesFrameworkAndReferencesTogether()
    {
        WritePackageApp("net10.0");
        WriteSourceProjects();

        var result = await RunDefault(convertPackageReferences: true, studioRoot: _app.Root);

        Assert.Equal(0, result.ExitCode);
        Assert.Equal("net11.0", Framework());
        var project = XDocument.Load(Path.Combine(_app.Root, "App", "App.csproj"));
        Assert.Empty(project.Descendants("PackageReference"));
        Assert.Equal(2, project.Descendants("ProjectReference").Count());
        Assert.Contains(
            "sdk:11.0-alpine",
            await File.ReadAllTextAsync(Path.Combine(_app.Root, "Dockerfile"), TestContext.Current.CancellationToken),
            StringComparison.Ordinal
        );
    }

    [Fact]
    public async Task DefaultUpgrade_InheritedPackageConversionRefusalPreservesProjectAndCompanionFiles()
    {
        WritePackageApp("net10.0");
        WriteSourceProjects();
        _app.Write(
            "Directory.Build.props",
            """
            <Project><ItemGroup><PackageReference Include="Altinn.App.Core" Version="9.0.0-preview.7" /></ItemGroup></Project>
            """
        );
        WriteDependentProject();
        _app.Write("schema.json", "{\"$schema\":\"https://altinncdn.no/schemas/json/layout/layout.schema.v1.json\"}");
        var declarations = FrameworkAndReferences();
        var companions = Snapshot("Dockerfile", "Tests/Tests.csproj", "App/schema.json", "App/Directory.Build.props");

        var result = await RunDefault(convertPackageReferences: true, studioRoot: _app.Root);

        Assert.Equal(1, result.ExitCode);
        Assert.Equal(declarations, FrameworkAndReferences());
        AssertUnchanged(companions);
        Assert.Contains("Altinn.App package references remain", Report(result), StringComparison.Ordinal);
        Assert.DoesNotContain("Target framework moved", Report(result), StringComparison.Ordinal);
    }
}
