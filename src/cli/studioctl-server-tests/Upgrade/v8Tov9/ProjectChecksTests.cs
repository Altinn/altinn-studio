using Altinn.Studio.Cli.Upgrade;
using Altinn.Studio.Cli.Upgrade.v8Tov9;
using Altinn.Studio.Common.AppTesting;
using Altinn.Studio.Common.Domain;
using Altinn.Studio.Common.Domain.App;

namespace Studioctl.Tests.Upgrade.v8Tov9;

public sealed class ProjectChecksTests
{
    private static ProjectChecks Inspect(string project, string? buildProps = null)
    {
        var app = TestApp.Empty().WithFile(AppPaths.Project, project);
        if (buildProps is not null)
            app = app.WithFile(AppPaths.BuildPropsName, buildProps);
        return new ProjectChecks(TestAppSource.Describe(app));
    }

    private static ProjectChecks Packages(string apiVersion, string? coreVersion = null, string? buildProps = null)
    {
        var coreReference = coreVersion is null
            ? ""
            : $"""<PackageReference Include="Altinn.App.Core" Version="{coreVersion}" />""";
        var xml = $"""
            <Project Sdk="Microsoft.NET.Sdk.Web">
              <ItemGroup>
                <PackageReference Include="Altinn.App.Api" Version="{apiVersion}" />
                {coreReference}
              </ItemGroup>
            </Project>
            """;
        return Inspect(xml, buildProps);
    }

    [Theory]
    [InlineData("8.12.13", "9.0.5", "9.0.5", true)]
    [InlineData("8.12.13", "9.0.7", "9.0.5", true)]
    [InlineData("8.12.13", "8.12.13", "9.0.5", false)]
    [InlineData("8.12.13", "9.0.5", "8.12.13", false)]
    [InlineData("8.12.13", "9.0.5", null, false)]
    [InlineData("8.12.13", "9.0.5", "10.0.0", false)]
    [InlineData("8.12.13", "9.0.4", "9.0.5", false)]
    [InlineData("8.12.13", "9.*", "9.0.5", false)]
    [InlineData("9.0.6", "9.0.5", "9.0.6", false)]
    [InlineData("9.0.6", "9.0.6", "9.0.7", true)]
    public void FinalProjectMustPreserveEachPackageAndItsFloor(
        string sourceVersion,
        string api,
        string? core,
        bool accepted
    )
    {
        static AppDescription Describe(string api, string? core, bool reverse)
        {
            var a = $"""<PackageReference Include="Altinn.App.Api" version="{api}" />""";
            var b = core is null ? "" : $"""<PackageReference Include="Altinn.App.Core" Version="{core}" />""";
            var project = $"<Project><ItemGroup>{(reverse ? b + a : a + b)}</ItemGroup></Project>";
            return TestAppSource.Describe(TestApp.Empty().WithFile(AppPaths.Project, project));
        }

        var source = Describe(sourceVersion, sourceVersion, false);
        var candidate = Describe(api, core, true);
        var problem = V8Tov9Upgrade.VerifyTarget(SemanticVersion.Parse("9.0.5"), source, candidate);
        if (accepted)
        {
            Assert.Null(problem);
            return;
        }

        Assert.NotNull(problem);
        Assert.True(problem.IsFailure);
        Assert.Equal("project.packageTargetMismatch", problem.Code);
        Assert.Equal(AppPaths.Project, Assert.Single(problem.Evidence).Path);
        Assert.Contains("9.0.5", problem.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("[8.11.3]")]
    [InlineData(" [ 08.11.3.0 ] ")]
    [InlineData("8.11")]
    [InlineData("[8.5,8.99]")]
    [InlineData("[8.0,9.0)")]
    [InlineData("[8.0,9.0.0-0)")]
    [InlineData("8.*")]
    [InlineData("8.11.3")]
    public void SupportedSourceVersion_AcceptsVariousNuGetVersionSyntaxes_WhenBothPackagesDeclared(string apiVersion)
    {
        var checks = Packages(apiVersion, coreVersion: apiVersion);

        Assert.True(checks.SupportedSourceVersion());
    }

    [Fact]
    public void AResolvedPropertyDoesNotMakeTheDeclarationEditable()
    {
        var checks = Inspect(
            """
            <Project>
              <PropertyGroup><AppVersion>8.11.3</AppVersion></PropertyGroup>
              <ItemGroup><PackageReference Include="Altinn.App.Api" Version="$(AppVersion)" /></ItemGroup>
            </Project>
            """
        );

        Assert.Equal(8, checks.DeclaredLibrary?.Major);
        Assert.False(checks.SupportedSourceVersion());
        Assert.Equal("8.11.3", checks.UneditableSourceVersion);
    }

    [Fact]
    public void SupportedSourceVersion_AcceptsApiOnly_WhenCoreIsNotExplicitlyDeclared()
    {
        var checks = Packages("[8.11.3]");

        Assert.True(checks.SupportedSourceVersion());
    }

    [Fact]
    public void SupportedSourceVersion_StillValidatesCore_WhenExplicitlyDeclaredAndOutOfRange()
    {
        var checks = Packages("8.11.3", coreVersion: "7.5.0");

        Assert.False(checks.SupportedSourceVersion());
    }

    [Theory]
    [InlineData("8.11.3", "9.0.0")]
    [InlineData("9.0.0", "8.11.3")]
    public void MixedMajorVersionsRemainUnsupportedWhenCoreHasDifferentCasing(string apiVersion, string coreVersion)
    {
        var checks = Inspect(
            $"""
            <Project><ItemGroup>
              <PackageReference Include="Altinn.App.Api" Version="{apiVersion}" />
              <PackageReference Include="altinn.app.core" Version="{coreVersion}" />
            </ItemGroup></Project>
            """
        );

        Assert.False(checks.SupportedSourceVersion());
        Assert.False(checks.IsTargetVersion());
    }

    [Fact]
    public void SupportedSourceVersion_Rejects_WhenApiIsMissing()
    {
        var xml = """
            <Project Sdk="Microsoft.NET.Sdk.Web">
              <ItemGroup>
                <PackageReference Include="Altinn.App.Core" Version="8.11.3" />
              </ItemGroup>
            </Project>
            """;
        var checks = Inspect(xml);

        Assert.False(checks.SupportedSourceVersion());
    }

    [Theory]
    [InlineData("7.5.0")]
    [InlineData("9.0.0")]
    [InlineData("[7.0,8.0)")]
    [InlineData("[8.0,9.0]")]
    [InlineData("[8.0,10.0)")]
    [InlineData("[8.0,9.0.0-preview.2)")]
    [InlineData(" [8.0,10.0) ")]
    [InlineData("[8.0,)")]
    [InlineData("(,9.0)")]
    [InlineData("[8.*,10)")]
    [InlineData("8.5.0.1")]
    [InlineData("$(Version)")]
    public void SupportedSourceVersion_Rejects_WhenApiDoesNotEstablishAV8Target(string apiVersion)
    {
        var checks = Packages(apiVersion);

        Assert.False(checks.SupportedSourceVersion());
    }

    [Fact]
    public void SupportedSourceVersion_Accepts_WhenUsingProjectReferencesInsteadOfPackageReferences()
    {
        var xml = """
            <Project Sdk="Microsoft.NET.Sdk.Web">
              <ItemGroup>
                <ProjectReference Include="../../../src/Altinn.App.Api/Altinn.App.Api.csproj" />
                <ProjectReference Include="../../../src/Altinn.App.Core/Altinn.App.Core.csproj" />
              </ItemGroup>
            </Project>
            """;
        var checks = Inspect(xml);

        Assert.True(checks.SupportedSourceVersion());
    }

    [Fact]
    public void SupportedSourceVersion_Accepts_WhenProjectReferencesComeFromDirectoryBuildProps()
    {
        var checks = Inspect(
            """<Project Sdk="Microsoft.NET.Sdk.Web" />""",
            """
            <Project>
              <ItemGroup>
                <ProjectReference Include="$(MSBuildThisFileDirectory)../src/Altinn.App.Api/Altinn.App.Api.csproj" />
              </ItemGroup>
            </Project>
            """
        );

        Assert.True(checks.SupportedSourceVersion());
    }

    [Theory]
    [InlineData("9.0.0")]
    [InlineData("9.*")]
    [InlineData("[9.1.2]")]
    [InlineData("[9.0,10.0)")]
    public void IsTargetVersion_AcceptsV9ForSafeUpgradeReruns(string version)
    {
        var checks = Packages(version, coreVersion: version);

        Assert.True(checks.IsTargetVersion());
    }

    [Theory]
    [InlineData("8.8.0", "9.0.0")]
    [InlineData("9.0.0", "8.8.0")]
    [InlineData("10.0.0", "10.0.0")]
    [InlineData("[9,11)", "9.*")]
    [InlineData("9.*", "[9,10]")]
    public void IsTargetVersion_RejectsMixedOrDifferentMajorVersions(string apiVersion, string coreVersion)
    {
        var checks = Packages(apiVersion, coreVersion);

        Assert.False(checks.IsTargetVersion());
    }

    [Theory]
    [InlineData("9.0.0-preview.8", "9.0.0-preview.8")]
    [InlineData("[9.0.0-preview.9]", "9.0.0-preview.9")]
    [InlineData("9.0-preview.8", "9.0.0-preview.8")]
    [InlineData("9.0.0.0-preview.8", "9.0.0-preview.8")]
    public void DeclaredLibrary_NormalizesCompatibleExactPins(string declaredVersion, string normalizedVersion)
    {
        foreach (
            var checks in new[] { Packages(declaredVersion, coreVersion: declaredVersion), Packages(declaredVersion) }
        )
        {
            Assert.Equal(normalizedVersion, checks.DeclaredLibrary?.SemanticVersion?.Value);
            Assert.False(checks.HasAmbiguousPackageVersions());
        }
    }

    [Theory]
    [InlineData("9.*")]
    [InlineData("[9.0.0-preview.7,9.0.0-preview.10)")]
    public void DeclaredLibrary_RangesDoNotProveAnExactVersion(string version)
    {
        var checks = Packages(version);

        Assert.True(checks.IsTargetVersion());
        Assert.True(checks.HasAmbiguousPackageVersions());
        Assert.Null(checks.DeclaredLibrary?.SemanticVersion?.Value);
    }

    [Fact]
    public void ConditionalApiDeclarationsDoNotAuthorizeEditing()
    {
        var checks = Inspect(
            """
            <Project><ItemGroup>
              <PackageReference Include="Altinn.App.Api" Version="9.0.0-preview.8" Condition="'$(Configuration)' == 'Debug'" />
              <PackageReference Include="Altinn.App.Api" Version="9.0.0-preview.9" Condition="'$(Configuration)' == 'Release'" />
            </ItemGroup></Project>
            """
        );

        Assert.Null(checks.DeclaredLibrary);
        Assert.False(checks.IsTargetVersion());
    }

    [Theory]
    [InlineData("9.0.0-preview.7", true)]
    [InlineData("$(AltinnCoreVersion)", true)]
    [InlineData("9.*", true)]
    [InlineData("[9.0.0-preview.8,10.0.0)", true)]
    [InlineData("10.0.0", true)]
    [InlineData("9.0.0-preview.8", false)]
    [InlineData("[9.0.0-preview.9]", false)]
    public void HasUnsupportedInheritedPackageVersions_RequiresCompatibleExactV9Pins(string version, bool unsupported)
    {
        var checks = Packages(
            "9.0.0-preview.8",
            buildProps: $"""<Project><ItemGroup><PackageReference Include="Altinn.App.Core" Version="{version}" /></ItemGroup></Project>"""
        );

        Assert.Equal(unsupported, checks.HasUnsupportedInheritedPackageVersions("9.0.0-preview.8"));
        Assert.True(checks.HasInheritedAltinnPackageReferences());
    }

    [Theory]
    [InlineData(
        "<ProjectReference Include=\"../Library/Altinn.App.Api.csproj\" Condition=\"'$(UseLocalAltinn)' == 'true'\" />",
        false,
        true
    )]
    [InlineData(
        "<ProjectReference Include=\"../Library/Altinn.App.Api.csproj\" Condition=\"'$(UseLocalAltinn)' == 'true'\" />",
        true,
        true
    )]
    [InlineData("<ProjectReference Include=\"../Library/Altinn.App.Core.csproj\" />", false, false)]
    [InlineData("<ProjectReference Include=\"../Library/Altinn.App.Core.csproj\" />", true, false)]
    public void HasMixedAltinnReferences_DetectsLocalAndInheritedSourceDeclarations(
        string sourceReference,
        bool inherited,
        bool conditional
    )
    {
        var packages = """<PackageReference Include="Altinn.App.Api" Version="9.0.0-preview.8" />""";
        var checks = Inspect(
            $"<Project><ItemGroup>{packages}{(inherited ? "" : sourceReference)}</ItemGroup></Project>",
            inherited ? $"<Project><ItemGroup>{sourceReference}</ItemGroup></Project>" : null
        );

        Assert.True(checks.HasMixedAltinnReferences());
        Assert.Equal(conditional, checks.HasConditionalAltinnProjectReferences());
    }

    [Fact]
    public void HasConditionalAltinnProjectReferences_DetectsConditionOnTheItemGroup()
    {
        var checks = Inspect(
            """
            <Project><ItemGroup Condition="'$(UseLocalAltinn)' == 'true'">
              <ProjectReference Include="../Library/Altinn.App.Api.csproj" />
            </ItemGroup></Project>
            """
        );

        Assert.True(checks.HasConditionalAltinnProjectReferences());
        Assert.False(checks.HasMixedAltinnReferences());
    }

    [Fact]
    public void ForApp_DiscoversParentDirectoryBuildPropsWithinRepositoryOrStudioBoundary()
    {
        var root = Directory.CreateTempSubdirectory("studioctl-parent-props-");
        try
        {
            var studio = root.FullName;
            var appsDir = Path.Join(studio, "src", "test", "apps");
            var appRoot = Path.Join(appsDir, "frontend-test");
            Directory.CreateDirectory(Path.Join(appRoot, "App"));
            File.WriteAllText(
                Path.Join(appsDir, "Directory.Build.props"),
                """
                <Project>
                  <ItemGroup>
                    <ProjectReference Include="../../App/backend/src/Altinn.App.Api/Altinn.App.Api.csproj" />
                    <ProjectReference Include="../../App/backend/src/Altinn.App.Core/Altinn.App.Core.csproj" />
                  </ItemGroup>
                </Project>
                """
            );
            File.WriteAllText(
                Path.Join(appRoot, "App", "App.csproj"),
                """<Project Sdk="Microsoft.NET.Sdk.Web"><PropertyGroup><TargetFramework>net11.0</TargetFramework></PropertyGroup></Project>"""
            );

            using var workspace = UpgradeWorkspace.Create(appRoot, TestContext.Current.CancellationToken);
            var app = UpgradeApp.From(workspace);

            // Without a .git or Studio boundary, does not walk above the app directory.
            Assert.False(ProjectChecks.ForApp(app).SupportedSourceVersion());

            // With Studio root boundary, inherits the shared parent Directory.Build.props.
            var viaStudio = ProjectChecks.ForApp(app, studio);
            Assert.True(viaStudio.HasAltinnProjectReferences());
            Assert.True(viaStudio.SupportedSourceVersion());

            // With a .git boundary at the enclosing repo root, discovers it without an explicit studioRoot too.
            Directory.CreateDirectory(Path.Join(studio, ".git"));
            var viaGit = ProjectChecks.ForApp(app);
            Assert.True(viaGit.HasAltinnProjectReferences());
            Assert.True(viaGit.SupportedSourceVersion());
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [Fact]
    public void SupportedSourceVersion_AcceptsPullRequestBuildsOfTheAppPackages()
    {
        var checks = Inspect(
            """
            <Project><ItemGroup>
              <PackageReference Include="Altinn.App.Api.Experimental" Version="8.12.15-pr.6845.pdf-preview-v8.e2930d84" />
              <PackageReference Include="Altinn.App.Core.Experimental" Version="8.12.15-pr.6845.pdf-preview-v8.e2930d84" />
            </ItemGroup></Project>
            """
        );

        Assert.True(checks.SupportedSourceVersion());
        Assert.False(checks.IsTargetVersion());
    }

    [Theory]
    [InlineData("Altinn.App.Clients.Fiks", true)]
    [InlineData("Altinn.App.Clients.Fiks.Experimental", true)]
    [InlineData("Other.Package", false)]
    public void ReferencesFiksClient_FindsTheReleasedPackageAndItsPullRequestBuilds(string package, bool expected)
    {
        var checks = Inspect(
            $"""
            <Project><ItemGroup>
              <PackageReference Include="Altinn.App.Api" Version="8.12.18" />
              <PackageReference Include="{package}" Version="8.12.18" />
            </ItemGroup></Project>
            """
        );

        Assert.Equal(expected, checks.ReferencesFiksClient());
    }

    [Fact]
    public void HasUnsupportedInheritedPackageVersions_FindsAPullRequestBuild()
    {
        var checks = Packages(
            "9.0.0-preview.16",
            buildProps: """<Project><ItemGroup><PackageReference Include="Altinn.App.Clients.Fiks.Experimental" Version="9.0.0-preview.16-pr.1" /></ItemGroup></Project>"""
        );

        Assert.True(checks.HasUnsupportedInheritedPackageVersions("9.0.0-preview.8"));
    }

    [Fact]
    public void ChecksAFiksReferenceInDirectoryBuildProps()
    {
        var checks = Packages(
            "8.12.18",
            buildProps: """<Project><ItemGroup><PackageReference Include="Altinn.App.Clients.Fiks" Version="8.12.18" /></ItemGroup></Project>"""
        );

        Assert.True(checks.ReferencesFiksClient());
        Assert.True(checks.HasInheritedAltinnPackageReferences());
        Assert.True(checks.HasUnsupportedInheritedPackageVersions("9.0.0-preview.8"));
    }

    [Theory]
    [InlineData(
        """<PackageReference Include="Altinn.App.Api.Experimental" Version="8.12.15-pr.1" /><PackageReference Include="Altinn.App.Core.Experimental" Version="8.12.15-pr.1" />""",
        """<PackageReference Include="Altinn.App.Api" Version="9.0.5" /><PackageReference Include="Altinn.App.Core" Version="9.0.5" />""",
        true
    )]
    [InlineData(
        """<PackageReference Include="Altinn.App.Api" Version="8.12.18" /><PackageReference Include="Altinn.App.Api.Experimental" Version="8.12.15-pr.1" />""",
        """<PackageReference Include="Altinn.App.Api" Version="9.0.5" />""",
        true
    )]
    [InlineData(
        """<PackageReference Include="Altinn.App.Api.Experimental" Version="8.12.15-pr.1" />""",
        """<PackageReference Include="Altinn.App.Api.Experimental" Version="9.0.5" />""",
        false
    )]
    public void VerifyTarget_AcceptsAPullRequestBuildMovedToTheReleasedPackage(
        string before,
        string after,
        bool accepted
    )
    {
        static AppDescription Describe(string references) =>
            TestAppSource.Describe(
                TestApp.Empty().WithFile(AppPaths.Project, $"<Project><ItemGroup>{references}</ItemGroup></Project>")
            );

        var problem = V8Tov9Upgrade.VerifyTarget(SemanticVersion.Parse("9.0.5"), Describe(before), Describe(after));

        Assert.Equal(accepted, problem is null);
    }

    [Fact]
    public void StopsAtAPullRequestBuildUnderACondition()
    {
        var checks = Inspect(
            """
            <Project><ItemGroup>
              <PackageReference Include="Altinn.App.Api" Version="8.12.18" />
            </ItemGroup><ItemGroup Condition="'$(Configuration)' == 'Release'">
              <PackageReference Include="Altinn.App.Api.Experimental" Version="8.12.15-pr.1" Aliases="Preview" />
            </ItemGroup></Project>
            """
        );

        // The upgrade stops before it edits anything, also when it converts to project references.
        Assert.False(checks.SupportedSourceVersion());
        Assert.False(checks.IsTargetVersion());
    }
}
