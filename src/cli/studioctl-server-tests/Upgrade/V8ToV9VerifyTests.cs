using System.Text;
using Altinn.Studio.Cli.Upgrade;
using Altinn.Studio.Cli.Upgrade.V8ToV9;
using Altinn.Studio.Common.AppTesting;
using Altinn.Studio.Common.Domain.App;
using NuGet.Versioning;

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

    [Theory]
    [InlineData("Altinn.App.Api.Experimental", "8.12.15-pr.1", "Altinn.App.Api", "9.0.5", true)]
    [InlineData("Altinn.App.Api.Experimental", "9.1.0-pr.1", "Altinn.App.Api", "9.0.5", true)]
    [InlineData("Altinn.App.Api.Experimental", "8.12.15-pr.1", "Altinn.App.Api.Experimental", "9.0.5", false)]
    public void AcceptsAPullRequestBuildMovedToTheReleasedPackageOnly(
        string package,
        string version,
        string movedPackage,
        string movedVersion,
        bool accepted
    )
    {
        static AppDescription Project(string package, string version) =>
            Describe(
                $"""<Project><ItemGroup><PackageReference Include="{package}" Version="{version}" /></ItemGroup></Project>"""
            );

        var problem = new V8ToV9Upgrade().VerifyProject(Project(package, version), Project(movedPackage, movedVersion));

        Assert.Equal(accepted ? null : "project.packageTargetMismatch", problem?.Code);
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

    private static AppFileContent Content(string text) => new(() => Encoding.UTF8.GetBytes(text));

    private static V9Packages WithRestored(AppSnapshot source, string? restoredProjectXml = null, string? error = null)
    {
        var projectPath = AppPath.Parse(AppPaths.Project);
        var projectBytes = restoredProjectXml is not null
            ? Encoding.UTF8.GetBytes(restoredProjectXml)
            : source.Find(projectPath)?.Content.Bytes.ToArray()
                ?? throw new InvalidOperationException("Missing project file.");
        Assert.True(ProjectFileDocument.TryParse(projectBytes, out var doc, out _));
        var restored = new RestoredPlan(
            source,
            ProjectFile.Read(doc),
            new RestoreResult(new Dictionary<string, NuGetVersion>(), error, null),
            []
        );
        return new V9Packages(null, null, [], [], [], new Dictionary<string, NuGetVersion>(), restored);
    }

    [Fact]
    public void MatchesRestoredReturnsFalseWhenRestoredPlanIsMissingOrFailed()
    {
        var projectPath = AppPath.Parse(AppPaths.Project);
        const string xml = """
            <Project Sdk="Microsoft.NET.Sdk.Web">
              <PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup>
              <ItemGroup><PackageReference Include="Altinn.App.Api" Version="9.0.0" /></ItemGroup>
            </Project>
            """;
        var source = UpgradeRun.Snapshot(TestApp.Empty().WithFile(AppPaths.Project, xml));

        var missing = new V9Packages(null, null, [], [], [], new Dictionary<string, NuGetVersion>());
        var failed = WithRestored(source, error: "NU1101: package not found");

        Assert.False(missing.MatchesRestored(source, projectPath));
        Assert.False(failed.MatchesRestored(source, projectPath));
    }

    [Fact]
    public void MatchesRestoredIgnoresNonRestoreProjectPropertiesAndRejectsRestoreAffectingChanges()
    {
        var projectPath = AppPath.Parse(AppPaths.Project);
        const string baseXml = """
            <Project Sdk="Microsoft.NET.Sdk.Web">
              <PropertyGroup>
                <TargetFramework>net10.0</TargetFramework>
              </PropertyGroup>
              <ItemGroup>
                <PackageReference Include="Altinn.App.Api" Version="9.0.0" />
              </ItemGroup>
            </Project>
            """;
        var source = UpgradeRun.Snapshot(TestApp.Empty().WithFile(AppPaths.Project, baseXml));
        var packages = WithRestored(source);

        var withNonRestoreProps = source.With(
            projectPath,
            Content(
                """
                <Project Sdk="Microsoft.NET.Sdk.Web">
                  <PropertyGroup>
                    <TargetFramework>net10.0</TargetFramework>
                    <AssemblyName>MyCustomApp</AssemblyName>
                    <ImplicitUsings>enable</ImplicitUsings>
                    <NoWarn>$(NoWarn);1591;1998</NoWarn>
                  </PropertyGroup>
                  <ItemGroup>
                    <PackageReference Include="Altinn.App.Api" Version="9.0.0" />
                  </ItemGroup>
                </Project>
                """
            )
        );
        Assert.True(packages.MatchesRestored(withNonRestoreProps, projectPath));

        var withChangedTfm = source.With(
            projectPath,
            Content(baseXml.Replace("net10.0", "net11.0", StringComparison.Ordinal))
        );
        Assert.False(packages.MatchesRestored(withChangedTfm, projectPath));

        var withChangedPackage = source.With(
            projectPath,
            Content(baseXml.Replace("9.0.0", "9.0.1", StringComparison.Ordinal))
        );
        Assert.False(packages.MatchesRestored(withChangedPackage, projectPath));

        var withRestoreProperty = source.With(
            projectPath,
            Content(
                baseXml.Replace(
                    "</PropertyGroup>",
                    "<RestorePackagesWithLockFile>true</RestorePackagesWithLockFile></PropertyGroup>",
                    StringComparison.Ordinal
                )
            )
        );
        Assert.False(packages.MatchesRestored(withRestoreProperty, projectPath));

        var withDifferentSdk = source.With(
            projectPath,
            Content(baseXml.Replace("Microsoft.NET.Sdk.Web", "Microsoft.NET.Sdk", StringComparison.Ordinal))
        );
        Assert.False(packages.MatchesRestored(withDifferentSdk, projectPath));

        var withImport = source.With(
            projectPath,
            Content(
                baseXml.Replace(
                    "</Project>",
                    """<Import Project="extra.props" /></Project>""",
                    StringComparison.Ordinal
                )
            )
        );
        Assert.False(packages.MatchesRestored(withImport, projectPath));

        Assert.False(packages.MatchesRestored(source.Without(projectPath), projectPath));
    }

    [Fact]
    public void MatchesRestoredIgnoresUnrelatedProjectsButRechecksProjectReferences()
    {
        var projectPath = AppPath.Parse(AppPaths.Project);
        var siblingPath = AppPath.Parse("Tests/Tests.csproj");

        const string withoutRefXml = """
            <Project Sdk="Microsoft.NET.Sdk.Web">
              <PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup>
              <ItemGroup><PackageReference Include="Altinn.App.Api" Version="9.0.0" /></ItemGroup>
            </Project>
            """;
        var sourceWithoutRef = UpgradeRun.Snapshot(
            TestApp.Empty().WithFile(AppPaths.Project, withoutRefXml).WithFile(siblingPath.Value, "<Project />")
        );
        var packagesWithoutRef = WithRestored(sourceWithoutRef);

        Assert.True(
            packagesWithoutRef.MatchesRestored(
                sourceWithoutRef
                    .With(
                        siblingPath,
                        Content(
                            "<Project><PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup></Project>"
                        )
                    )
                    .With(AppPath.Parse("Other/Lib.fsproj"), Content("<Project />")),
                projectPath
            )
        );

        const string withRefXml = """
            <Project Sdk="Microsoft.NET.Sdk.Web">
              <PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup>
              <ItemGroup>
                <PackageReference Include="Altinn.App.Api" Version="9.0.0" />
                <ProjectReference Include="../Tests/Tests.csproj" />
              </ItemGroup>
            </Project>
            """;
        var sourceWithRef = UpgradeRun.Snapshot(
            TestApp.Empty().WithFile(AppPaths.Project, withRefXml).WithFile(siblingPath.Value, "<Project />")
        );
        var packagesWithRef = WithRestored(sourceWithRef);

        Assert.False(packagesWithRef.MatchesRestored(sourceWithRef, projectPath));
        Assert.False(
            packagesWithRef.MatchesRestored(
                sourceWithRef.With(siblingPath, Content("<Project Sdk=\"Microsoft.NET.Sdk\" />")),
                projectPath
            )
        );
        Assert.False(packagesWithRef.MatchesRestored(sourceWithRef.Without(siblingPath), projectPath));
    }

    [Fact]
    public void MatchesRestoredIgnoresSolutionAndNonNuGetConfigFilesAndRejectsRestoreConfigChanges()
    {
        var projectPath = AppPath.Parse(AppPaths.Project);
        const string xml = """
            <Project Sdk="Microsoft.NET.Sdk.Web">
              <PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup>
              <ItemGroup><PackageReference Include="Altinn.App.Api" Version="9.0.0" /></ItemGroup>
            </Project>
            """;
        var source = UpgradeRun.Snapshot(
            TestApp
                .Empty()
                .WithFile(AppPaths.Project, xml)
                .WithFile("App.sln", "sln-v1")
                .WithFile("App.slnx", "<Solution />")
                .WithFile("App/web.config", "<configuration />")
                .WithFile("NuGet.Config", "<configuration />")
                .WithFile("App/packages.lock.json", "{}")
        );
        var packages = WithRestored(source);

        var onlyNonRestoreEdits = source
            .With(AppPath.Parse("App.sln"), Content("sln-v2"))
            .With(AppPath.Parse("App.slnx"), Content("<Solution><Project Path=\"App/App.csproj\" /></Solution>"))
            .With(AppPath.Parse("App/web.config"), Content("<configuration><system.webServer /></configuration>"))
            .With(AppPath.Parse("App/Program.cs"), Content("// edited"));
        Assert.True(packages.MatchesRestored(onlyNonRestoreEdits, projectPath));

        Assert.False(
            packages.MatchesRestored(
                source.With(
                    AppPath.Parse("NuGet.Config"),
                    Content("<configuration><packageSources /></configuration>")
                ),
                projectPath
            )
        );
        Assert.False(
            packages.MatchesRestored(
                source.With(AppPath.Parse("App/nuget.config"), Content("<configuration />")),
                projectPath
            )
        );
        Assert.False(
            packages.MatchesRestored(
                source.With(AppPath.Parse("Directory.Build.props"), Content("<Project><PropertyGroup /></Project>")),
                projectPath
            )
        );
        Assert.False(
            packages.MatchesRestored(
                source.With(AppPath.Parse("App/packages.lock.json"), Content("{\"version\":1}")),
                projectPath
            )
        );
        Assert.False(
            packages.MatchesRestored(
                source.With(AppPath.Parse("Directory.Build.targets"), Content("<Project />")),
                projectPath
            )
        );
        Assert.False(packages.MatchesRestored(source.With(AppPath.Parse("global.json"), Content("{}")), projectPath));
        Assert.False(
            packages.MatchesRestored(source.With(AppPath.Parse("Directory.Build.rsp"), Content("-p:A=1")), projectPath)
        );
    }

    [Theory]
    [InlineData(
        """<ItemGroup><PackageReference Include="Example" Condition="'$(AssemblyName)' == 'Altinn.Application'" /></ItemGroup>"""
    )]
    [InlineData("""<ItemGroup Condition="Exists('flag.txt')"><PackageReference Include="Example" /></ItemGroup>""")]
    [InlineData("""<Import Project="versions.xml" />""")]
    [InlineData(
        """<Choose><When Condition="Exists('flag.txt')"><ItemGroup><PackageReference Include="Example" /></ItemGroup></When></Choose>"""
    )]
    [InlineData("""<Target Name="Check" BeforeTargets="Restore"><Error Condition="!Exists('flag.txt')" /></Target>""")]
    [InlineData("""<Target Name="CopyXMLFromPackagesForBuild" AfterTargets="Build" BeforeTargets="Restore" />""")]
    [InlineData("""<Target Name="Custom" AfterTargets="Build" />""")]
    [InlineData(
        """<ItemGroup><PackageReference Include="Example.&#36;(AssemblyName)" Version="1.0.0" /></ItemGroup>"""
    )]
    [InlineData("""<ItemGroup><PackageReference Include="Example" Version="$(PackageVersion)" /></ItemGroup>""")]
    [InlineData("""<ItemGroup><PackageVersion Include="Example" Version="&#36;(Version)" /></ItemGroup>""")]
    public void RechecksRestoreWhenReferencesCanDependOnPropertiesOrFiles(string extra)
    {
        var path = AppPath.Parse(AppPaths.Project);
        var xml = $"<Project><PropertyGroup><AssemblyName>Altinn.App</AssemblyName></PropertyGroup>{extra}</Project>";
        var source = UpgradeRun.Snapshot(TestApp.Empty().WithFile(AppPaths.Project, xml).WithFile("App/flag.txt", ""));
        var after = source.With(
            path,
            Content(xml.Replace("Altinn.App", "Altinn.Application", StringComparison.Ordinal))
        );

        var packages = WithRestored(source);

        Assert.False(packages.MatchesRestored(after, path));
        Assert.False(packages.MatchesRestored(source.Without(AppPath.Parse("App/flag.txt")), path));
    }

    [Fact]
    public void ReusesRestoreForTheTemplateTargetThatCopiesDocumentationAfterBuild()
    {
        const string xml = """
            <Project Sdk="Microsoft.NET.Sdk.Web">
              <PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup>
              <Target Name="CopyXMLFromPackagesForBuild" AfterTargets="Build">
                <Copy SourceFiles="@(PackageReferenceFiles)" DestinationFolder="$(OutDir)" />
              </Target>
            </Project>
            """;
        var source = UpgradeRun.Snapshot(TestApp.Empty().WithFile(AppPaths.Project, xml));

        Assert.True(WithRestored(source).MatchesRestored(source, AppPath.Parse(AppPaths.Project)));
    }

    [Fact]
    public async Task CachedVerificationObservesCancellation()
    {
        var app = UpgradeRun.Snapshot(TestApp.Empty().WithFile(AppPaths.Project, "<Project />"));
        var packages = WithRestored(app);
        var source = app.Given(V9Packages.Value, packages).Given(V8Code.Analysis, null);
        var token = TestContext.Current.CancellationToken;
        using var tools = new ToolFolder();
        var values = new Derivations(source, [V9Packages.Value, V8Code.Analysis], tools, new Report(), token);
        await values.Ensure(V9Packages.Value);
        await values.Ensure(V8Code.Analysis);
        var run = new VerificationRun(values, tools, new CancellationToken(canceled: true));

        Assert.True(packages.MatchesRestored(source, AppPath.Parse(AppPaths.Project)));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            new V8ToV9Upgrade().Verify(source.Description, source, run)
        );
    }
}
