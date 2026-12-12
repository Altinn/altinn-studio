using Altinn.Studio.Cli.Upgrade.v8Tov9.ProjectChecks;

namespace Studioctl.Tests.Upgrade.v8Tov9;

public sealed class ProjectChecksTests : IDisposable
{
    private readonly TempAppFolder _app = new();

    public void Dispose() => _app.Dispose();

    private void CreateTempProject(string apiVersion, string? coreVersion = null)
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
        CreateTempFile(xml);
    }

    private void CreateTempFile(string xml) => _app.Write("App.csproj", xml);

    private ProjectChecks Inspect() => new(OfflineUpgrade.Describe(_app.Root));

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
        CreateTempProject(apiVersion, coreVersion: apiVersion);
        var checks = Inspect();

        Assert.True(checks.SupportedSourceVersion());
    }

    [Fact]
    public void AResolvedPropertyDoesNotMakeTheDeclarationEditable()
    {
        CreateTempFile(
            """
            <Project>
              <PropertyGroup><AppVersion>8.11.3</AppVersion></PropertyGroup>
              <ItemGroup><PackageReference Include="Altinn.App.Api" Version="$(AppVersion)" /></ItemGroup>
            </Project>
            """
        );

        var checks = Inspect();

        Assert.Equal(8, checks.DeclaredLibrary?.Major);
        Assert.False(checks.SupportedSourceVersion());
        Assert.Equal("8.11.3", checks.UneditableSourceVersion);
    }

    [Fact]
    public void SupportedSourceVersion_AcceptsApiOnly_WhenCoreIsNotExplicitlyDeclared()
    {
        CreateTempProject("[8.11.3]");
        var checks = Inspect();

        Assert.True(checks.SupportedSourceVersion());
    }

    [Fact]
    public void SupportedSourceVersion_StillValidatesCore_WhenExplicitlyDeclaredAndOutOfRange()
    {
        CreateTempProject("8.11.3", coreVersion: "7.5.0");
        var checks = Inspect();

        Assert.False(checks.SupportedSourceVersion());
    }

    [Theory]
    [InlineData("8.11.3", "9.0.0")]
    [InlineData("9.0.0", "8.11.3")]
    public void MixedMajorVersionsRemainUnsupportedWhenCoreHasDifferentCasing(string apiVersion, string coreVersion)
    {
        CreateTempFile(
            $"""
            <Project><ItemGroup>
              <PackageReference Include="Altinn.App.Api" Version="{apiVersion}" />
              <PackageReference Include="altinn.app.core" Version="{coreVersion}" />
            </ItemGroup></Project>
            """
        );
        var checks = Inspect();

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
        CreateTempFile(xml);
        var checks = Inspect();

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
        CreateTempProject(apiVersion);
        var checks = Inspect();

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
        CreateTempFile(xml);
        var checks = Inspect();

        Assert.True(checks.SupportedSourceVersion());
    }

    [Fact]
    public void SupportedSourceVersion_Accepts_WhenProjectReferencesComeFromDirectoryBuildProps()
    {
        File.WriteAllText(
            Path.Combine(_app.Root, "Directory.Build.props"),
            """
            <Project>
              <ItemGroup>
                <ProjectReference Include="$(MSBuildThisFileDirectory)../src/Altinn.App.Api/Altinn.App.Api.csproj" />
              </ItemGroup>
            </Project>
            """
        );
        _app.Write("App.csproj", """<Project Sdk="Microsoft.NET.Sdk.Web" />""");

        Assert.True(Inspect().SupportedSourceVersion());
    }

    [Theory]
    [InlineData("9.0.0")]
    [InlineData("9.*")]
    [InlineData("[9.1.2]")]
    [InlineData("[9.0,10.0)")]
    public void IsTargetVersion_AcceptsV9ForSafeUpgradeReruns(string version)
    {
        CreateTempProject(version, coreVersion: version);
        var checks = Inspect();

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
        CreateTempProject(apiVersion, coreVersion);
        var checks = Inspect();

        Assert.False(checks.IsTargetVersion());
    }

    [Theory]
    [InlineData("9.0.0-preview.8", "9.0.0-preview.8")]
    [InlineData("9.0.0-preview.9", "9.0.0-preview.9")]
    [InlineData("9.0-preview.8", "9.0.0-preview.8")]
    [InlineData("9.0.0.0-preview.8", "9.0.0-preview.8")]
    [InlineData("[9.0.0-preview.8]", "9.0.0-preview.8")]
    [InlineData("[9.0.0-preview.9]", "9.0.0-preview.9")]
    [InlineData("[9.0-preview.8]", "9.0.0-preview.8")]
    [InlineData("[9.0.0.0-preview.8]", "9.0.0-preview.8")]
    public void DeclaredLibrary_NormalizesCompatibleExactPins(string declaredVersion, string normalizedVersion)
    {
        CreateTempProject(declaredVersion, coreVersion: declaredVersion);
        var checks = Inspect();

        Assert.Equal(normalizedVersion, checks.DeclaredLibrary?.SemanticVersion?.Value);
        Assert.False(checks.HasAmbiguousPackageVersions());
    }

    [Theory]
    [InlineData("9.*")]
    [InlineData("[9.0.0-preview.7,9.0.0-preview.10)")]
    public void DeclaredLibrary_RangesDoNotProveAnExactVersion(string version)
    {
        CreateTempProject(version);
        var checks = Inspect();

        Assert.True(checks.IsTargetVersion());
        Assert.True(checks.HasAmbiguousPackageVersions());
        Assert.Null(checks.DeclaredLibrary?.SemanticVersion?.Value);
    }

    [Fact]
    public void DeclaredLibrary_UsesApiWithoutExplicitCore()
    {
        CreateTempProject("9.0.0-preview.8");
        var checks = Inspect();

        Assert.Equal("9.0.0-preview.8", checks.DeclaredLibrary?.SemanticVersion?.Value);
    }

    [Fact]
    public void ConditionalApiDeclarationsDoNotAuthorizeEditing()
    {
        CreateTempFile(
            """
            <Project><ItemGroup>
              <PackageReference Include="Altinn.App.Api" Version="9.0.0-preview.8" Condition="'$(Configuration)' == 'Debug'" />
              <PackageReference Include="Altinn.App.Api" Version="9.0.0-preview.9" Condition="'$(Configuration)' == 'Release'" />
            </ItemGroup></Project>
            """
        );

        var checks = Inspect();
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
        CreateTempProject("9.0.0-preview.8");
        _app.Write(
            "../Directory.Build.props",
            $"""<Project><ItemGroup><PackageReference Include="Altinn.App.Core" Version="{version}" /></ItemGroup></Project>"""
        );
        var checks = Inspect();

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
        CreateTempFile($"<Project><ItemGroup>{packages}{(inherited ? "" : sourceReference)}</ItemGroup></Project>");
        if (inherited)
            _app.Write("../Directory.Build.props", $"<Project><ItemGroup>{sourceReference}</ItemGroup></Project>");
        var checks = Inspect();

        Assert.True(checks.HasMixedAltinnReferences());
        Assert.Equal(conditional, checks.HasConditionalAltinnProjectReferences());
    }

    [Fact]
    public void HasConditionalAltinnProjectReferences_DetectsConditionOnTheItemGroup()
    {
        CreateTempFile(
            """
            <Project><ItemGroup Condition="'$(UseLocalAltinn)' == 'true'">
              <ProjectReference Include="../Library/Altinn.App.Api.csproj" />
            </ItemGroup></Project>
            """
        );
        var checks = Inspect();

        Assert.True(checks.HasConditionalAltinnProjectReferences());
        Assert.False(checks.HasMixedAltinnReferences());
    }
}
