using System.Text;
using System.Xml.Linq;
using Altinn.Studio.Cli.Upgrade;
using Altinn.Studio.Cli.Upgrade.ProjectFile;
using Altinn.Studio.Cli.Upgrade.v8Tov9;
using Altinn.Studio.Common.AppTesting;
using Altinn.Studio.Common.Domain.App;

namespace Studioctl.Tests.Upgrade.v8Tov9;

/// <summary>
/// Covers project-file edits, package-version preservation, and repeat upgrades.
/// </summary>
public sealed class ProjectFileRewriterTests : IDisposable
{
    private readonly TempAppFolder _app = new();

    public void Dispose() => _app.Dispose();

    private static string? VersionOf(XDocument doc, string packageId) =>
        doc.Descendants("PackageReference")
            .SingleOrDefault(e => e.Attribute("Include")?.Value == packageId)
            ?.Attribute("Version")
            ?.Value;

    private static void UpgradeAndApply(string path, string targetFramework)
    {
        var rewriter = new ProjectFileRewriter(path);
        rewriter.Upgrade("9.0.5", targetFramework);
        UpgradeWorkspace.ApplyDirect(rewriter.PlanEdits(TestContext.Current.CancellationToken));
    }

    private static IReadOnlyList<ProjectFileRewriter.PullRequestBuild> UpgradeTo(
        string path,
        string targetVersion,
        bool preserveNewerPackageVersions = false
    )
    {
        var rewriter = new ProjectFileRewriter(path);
        rewriter.Upgrade(targetVersion, "net11.0", preserveNewerPackageVersions);
        UpgradeWorkspace.ApplyDirect(rewriter.PlanEdits(TestContext.Current.CancellationToken));
        return rewriter.PullRequestBuilds;
    }

    private static IReadOnlyList<string> ConvertAndApply(string path, string repoRoot)
    {
        var rewriter = new ProjectFileRewriter(path);
        Assert.Null(rewriter.ConvertToProjectReferences(repoRoot, "net11.0"));
        UpgradeWorkspace.ApplyDirect(rewriter.PlanEdits(TestContext.Current.CancellationToken));
        return rewriter.LeftOutMetadata;
    }

    private ProjectChecks InspectProject() =>
        new(
            TestAppSource.Describe(
                TestApp.Empty().WithFile(AppPaths.Project, _app.ReadBytes(AppPaths.ProjectRelative(AppPaths.Project)))
            )
        );

    [Fact]
    public void MultipleOperationsReturnOneEditAgainstTheObservedProject()
    {
        var path = WriteConvertibleProject();
        var original = _app.ReadBytes("App.csproj");
        var rewriter = new ProjectFileRewriter(path);

        rewriter.SetTargetFramework("net11.0");
        Assert.True(rewriter.RemovePackageReference("Other.Package"));
        rewriter.EnableImplicitUsings("System.Linq");
        var edit = Assert.Single(rewriter.PlanEdits(TestContext.Current.CancellationToken));

        Assert.Equal(path, edit.Path);
        Assert.Equal(original, edit.Expected);
        Assert.Equal(original, _app.ReadBytes("App.csproj"));
        Assert.NotNull(edit.Proposed);
        var project = XDocument.Parse(Encoding.UTF8.GetString(edit.Proposed));
        Assert.Equal("net11.0", project.Descendants("TargetFramework").Single().Value);
        Assert.Null(VersionOf(project, "Other.Package"));
        Assert.Equal("System.Linq", project.Descendants("Using").Single().Attribute("Include")?.Value);
    }

    [Fact]
    public void AChangeAfterReadingTheProjectCannotBecomeTheExpectedRevision()
    {
        var path = WriteConvertibleProject();
        var original = _app.ReadBytes("App.csproj");
        var rewriter = new ProjectFileRewriter(path);
        _app.Write("App.csproj", "<Project />");

        rewriter.SetTargetFramework("net11.0");
        var edits = rewriter.PlanEdits(TestContext.Current.CancellationToken);

        Assert.Equal(original, Assert.Single(edits).Expected);
        Assert.Throws<IOException>(() => UpgradeWorkspace.ApplyDirect(edits));
        Assert.Equal("<Project />", _app.Read("App.csproj"));
    }

    [Theory]
    [InlineData("[8.11.3]")]
    [InlineData("[8.0,9.0)")]
    [InlineData("8.*")]
    public void Upgrade_NormalizesNuGetRangeSyntax_ToPlainTargetVersion(string sourceVersion)
    {
        var csproj = _app.Write(
            "App.csproj",
            $"""
            <Project Sdk="Microsoft.NET.Sdk.Web">
              <PropertyGroup>
                <TargetFramework>net8.0</TargetFramework>
              </PropertyGroup>
              <ItemGroup>
                <PackageReference Include="Altinn.App.Api" Version="{sourceVersion}" />
                <PackageReference Include="Altinn.App.Core" Version="{sourceVersion}" />
              </ItemGroup>
            </Project>
            """
        );

        UpgradeAndApply(csproj, "net11.0");

        var doc = XDocument.Load(csproj);
        // The range/bracket syntax must be fully replaced, not merely widened or left in place -
        // a leftover "[9.0.5]" or "[8.0,9.0)" would still restore, but would silently re-trigger
        // the same "not a supported source version" gate on the *next* upgrade attempt.
        Assert.Equal("9.0.5", VersionOf(doc, "Altinn.App.Api"));
        Assert.Equal("9.0.5", VersionOf(doc, "Altinn.App.Core"));
        Assert.Equal("net11.0", doc.Descendants("TargetFramework").Single().Value);
    }

    [Theory]
    [InlineData("Altinn.App.Api", "altinn.app.core")]
    [InlineData("altinn.app.api", "ALTINN.APP.CORE")]
    public void Upgrade_ChecksAndUpdatesTheSamePackagesRegardlessOfIdCasing(string api, string core)
    {
        var path = _app.Write(
            "App.csproj",
            $"""
            <Project Sdk="Microsoft.NET.Sdk.Web">
              <PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup>
              <ItemGroup>
                <PackageReference Include="{api}" Version="8.11.3" />
                <PackageReference Include="{core}" Version="8.11.3" />
                <PackageReference Include="Altinn.App.Core.Extra" Version="2.0.0" />
              </ItemGroup>
            </Project>
            """
        );

        var source = InspectProject();
        Assert.True(source.SupportedSourceVersion());
        Assert.Equal("8.11.3", source.DeclaredLibrary?.SemanticVersion?.Value);

        UpgradeAndApply(path, "net11.0");

        var project = XDocument.Load(path);
        Assert.Equal("9.0.5", VersionOf(project, api));
        Assert.Equal("9.0.5", VersionOf(project, core));
        Assert.Equal("2.0.0", VersionOf(project, "Altinn.App.Core.Extra"));
        var resumed = InspectProject();
        Assert.True(resumed.IsTargetVersion());
        Assert.Equal("9.0.5", resumed.DeclaredLibrary?.SemanticVersion?.Value);
    }

    [Theory]
    [InlineData("version", "Version")]
    [InlineData("Version", "VERSION")]
    public void UpgradeRewritesTheVersionAttributeThatTheProjectReaderRecognized(string api, string core)
    {
        var path = _app.Write(
            "App.csproj",
            $"""
            <Project Sdk="Microsoft.NET.Sdk.Web">
              <PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup>
              <ItemGroup>
                <PackageReference Include="Altinn.App.Api" {api}="8.12.13">
                  <CopyToOutputDirectory>PreserveNewest</CopyToOutputDirectory>
                </PackageReference>
                <PackageReference Include="Altinn.App.Core" {core}="8.12.13" />
              </ItemGroup>
            </Project>
            """
        );

        Assert.True(InspectProject().SupportedSourceVersion());
        UpgradeAndApply(path, "net11.0");

        var packages = XDocument.Load(path).Descendants("PackageReference").ToArray();
        Assert.Equal("9.0.5", packages[0].Attribute(api)?.Value);
        Assert.Equal("9.0.5", packages[1].Attribute(core)?.Value);
        Assert.All(packages, p => Assert.Equal(2, p.Attributes().Count()));
        Assert.Equal("PreserveNewest", packages[0].Element("CopyToOutputDirectory")?.Value);
        Assert.True(InspectProject().IsTargetVersion());
    }

    [Fact]
    public void Upgrade_LeavesAltinnAppCoreUndeclared_WhenOnlyApiWasPresent()
    {
        var csproj = _app.Write(
            "App.csproj",
            """
            <Project Sdk="Microsoft.NET.Sdk.Web">
              <PropertyGroup>
                <TargetFramework>net8.0</TargetFramework>
              </PropertyGroup>
              <ItemGroup>
                <PackageReference Include="Altinn.App.Api" Version="[8.11.3]" />
              </ItemGroup>
            </Project>
            """
        );

        UpgradeAndApply(csproj, "net10.0");

        var doc = XDocument.Load(csproj);
        Assert.Equal("9.0.5", VersionOf(doc, "Altinn.App.Api"));
        // ProjectChecks accepts this shape without an explicit Altinn.App.Core reference, since
        // Api pulls in a compatible Core transitively - but the rewriter has no logic to add one.
        // The app is left depending on Api's v9 Core floor implicitly; document that explicitly
        // here so a future change to either side doesn't silently drift out of sync.
        Assert.Null(VersionOf(doc, "Altinn.App.Core"));
        Assert.DoesNotContain(
            doc.Descendants("PackageReference"),
            e => e.Attribute("Include")?.Value == "Altinn.App.Core"
        );
    }

    [Fact]
    public void Upgrade_AlwaysBumpsExplicitCoreReference_RegardlessOfSourceVersion()
    {
        // ProjectChecks would already reject this project (Core explicitly 7.x fails the gate),
        // but the rewriter itself has no such gate - it must not be asked to run against project
        // shapes ProjectChecks rejects. This pins today's (unconditional) rewrite behavior.
        var csproj = _app.Write(
            "App.csproj",
            """
            <Project Sdk="Microsoft.NET.Sdk.Web">
              <PropertyGroup>
                <TargetFramework>net8.0</TargetFramework>
              </PropertyGroup>
              <ItemGroup>
                <PackageReference Include="Altinn.App.Api" Version="8.11.3" />
                <PackageReference Include="Altinn.App.Core" Version="7.5.0" />
              </ItemGroup>
            </Project>
            """
        );

        UpgradeAndApply(csproj, "net10.0");

        var doc = XDocument.Load(csproj);
        Assert.Equal("9.0.5", VersionOf(doc, "Altinn.App.Api"));
        Assert.Equal("9.0.5", VersionOf(doc, "Altinn.App.Core"));
    }

    [Fact]
    public void SetTargetFramework_UpdatesTheFrameworkAndIsIdempotent()
    {
        var path = _app.Write(
            "App.csproj",
            "<Project><PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup></Project>"
        );

        var rewriter = new ProjectFileRewriter(path);
        rewriter.SetTargetFramework("net11.0");
        UpgradeWorkspace.ApplyDirect(rewriter.PlanEdits(TestContext.Current.CancellationToken));
        Assert.Equal("net11.0", XDocument.Load(path).Descendants("TargetFramework").Single().Value);

        var rewritten = _app.ReadBytes("App.csproj");
        var repeated = new ProjectFileRewriter(path);
        repeated.SetTargetFramework("net11.0");
        Assert.Empty(repeated.PlanEdits(TestContext.Current.CancellationToken));
        Assert.Equal(rewritten, _app.ReadBytes("App.csproj"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void SetTargetFramework_WritesUtf8WithoutByteOrderMark(bool hadBom)
    {
        var content = Encoding.UTF8.GetBytes(
            "<Project><PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup></Project>"
        );
        var path = _app.WriteBytes("App.csproj", hadBom ? [.. Encoding.UTF8.Preamble, .. content] : content);

        var rewriter = new ProjectFileRewriter(path);
        rewriter.SetTargetFramework("net11.0");
        UpgradeWorkspace.ApplyDirect(rewriter.PlanEdits(TestContext.Current.CancellationToken));

        var rewritten = _app.ReadBytes("App.csproj");
        Assert.False(rewritten.AsSpan().StartsWith(Encoding.UTF8.Preamble));
        Assert.Equal("net11.0", XDocument.Load(path).Descendants("TargetFramework").Single().Value);
    }

    [Theory]
    [InlineData("9.0.0-preview.7", "9.0.0-preview.9", "9.0.0-preview.8", "9.0.0-preview.9")]
    [InlineData("9.0.0-preview.9", "9.0.0-preview.7", "9.0.0-preview.9", "9.0.0-preview.8")]
    [InlineData("[9.0.0-preview.9]", "9.0.0-preview.7", "[9.0.0-preview.9]", "9.0.0-preview.8")]
    public void Upgrade_RaisesOlderReferencesPreservesNewerPinsAndIsIdempotent(
        string apiVersion,
        string coreVersion,
        string expectedApi,
        string expectedCore
    )
    {
        var path = _app.Write(
            "App.csproj",
            $"""
            <Project><PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup>
              <ItemGroup>
                <PackageReference Include="Altinn.App.Api" Version="{apiVersion}" />
                <PackageReference Include="Altinn.App.Core" Version="{coreVersion}" />
              </ItemGroup>
            </Project>
            """
        );

        var rewriter = new ProjectFileRewriter(path);
        var changes = rewriter.Upgrade("9.0.0-preview.8", "net11.0", preserveNewerPackageVersions: true);
        UpgradeWorkspace.ApplyDirect(rewriter.PlanEdits(TestContext.Current.CancellationToken));

        var edit = Assert.Single(changes);
        Assert.Equal(apiVersion == expectedApi ? "Altinn.App.Core" : "Altinn.App.Api", edit.PackageId);
        Assert.Equal("9.0.0-preview.7", edit.PreviousVersion);
        Assert.Equal("9.0.0-preview.8", edit.TargetVersion);
        var doc = XDocument.Load(path);
        Assert.Equal("net11.0", doc.Descendants("TargetFramework").Single().Value);
        Assert.Equal(expectedApi, VersionOf(doc, "Altinn.App.Api"));
        Assert.Equal(expectedCore, VersionOf(doc, "Altinn.App.Core"));
        var rewritten = _app.ReadBytes("App.csproj");

        var repeat = new ProjectFileRewriter(path);
        var repeated = repeat.Upgrade("9.0.0-preview.8", "net11.0", preserveNewerPackageVersions: true);
        Assert.Empty(repeat.PlanEdits(TestContext.Current.CancellationToken));

        Assert.Empty(repeated);
        Assert.Equal(rewritten, _app.ReadBytes("App.csproj"));
    }

    [Fact]
    public void ConvertToProjectReferences_UpdatesFrameworkKeepsOtherPackagesAndIsIdempotent()
    {
        var path = WriteConvertibleProject();
        var packages = new[] { "Altinn.App.Api", "Altinn.App.Core" };
        foreach (var package in packages)
            _app.Write($"../src/App/backend/src/{package}/{package}.csproj", "<Project />");

        var rewriter = new ProjectFileRewriter(path);
        Assert.Null(rewriter.ConvertToProjectReferences(_app.Root, "net11.0"));
        UpgradeWorkspace.ApplyDirect(rewriter.PlanEdits(TestContext.Current.CancellationToken));

        var doc = XDocument.Load(path);
        Assert.Equal("net11.0", doc.Descendants("TargetFramework").Single().Value);
        Assert.Equal("1.0.0", VersionOf(doc, "Other.Package"));
        Assert.Single(doc.Descendants("PackageReference"));
        Assert.Equal(
            packages.Select(package =>
                Path.GetRelativePath(
                    Path.Combine(_app.Root, "App"),
                    Path.Combine(_app.Root, "src", "App", "backend", "src", package, package + ".csproj")
                )
            ),
            doc.Descendants("ProjectReference")
                .Select(reference => reference.Attribute("Include")?.Value)
                .Order(StringComparer.Ordinal)
        );
        var rewritten = _app.ReadBytes("App.csproj");

        var repeat = new ProjectFileRewriter(path);
        Assert.Null(repeat.ConvertToProjectReferences(_app.Root, "net11.0"));
        Assert.Empty(repeat.PlanEdits(TestContext.Current.CancellationToken));

        Assert.Equal(rewritten, _app.ReadBytes("App.csproj"));
    }

    [Fact]
    public void ConvertToProjectReferences_MissingSourceProjectPreservesFrameworkAndReferences()
    {
        var path = WriteConvertibleProject();
        _app.Write("../src/App/backend/src/Altinn.App.Core/Altinn.App.Core.csproj", "<Project />");
        var original = _app.ReadBytes("App.csproj");

        var rewriter = new ProjectFileRewriter(path);
        var missing = rewriter.ConvertToProjectReferences(_app.Root, "net11.0");

        Assert.Empty(rewriter.PlanEdits(TestContext.Current.CancellationToken));

        Assert.NotNull(missing);
        Assert.Equal("Altinn.App.Api", missing.PackageId);
        Assert.Equal("Altinn.App.Api.csproj", Path.GetFileName(missing.ProjectPath));
        Assert.Equal(original, _app.ReadBytes("App.csproj"));
    }

    [Fact]
    public void Upgrade_CancellationPreservesFrameworkAndReferences()
    {
        var path = WriteConvertibleProject();
        var original = _app.ReadBytes("App.csproj");
        var rewriter = new ProjectFileRewriter(path);
        rewriter.Upgrade("9.0.0-preview.8", "net11.0");

        Assert.ThrowsAny<OperationCanceledException>(() => rewriter.PlanEdits(new CancellationToken(canceled: true)));

        Assert.Equal(original, _app.ReadBytes("App.csproj"));
    }

    [Fact]
    public void SetTargetFramework_SerializationFailurePreservesOriginalBytes()
    {
        byte[] original =
        [
            0xEF,
            0xBB,
            0xBF,
            .. Encoding.UTF8.GetBytes(
                "<Project>\r\n  <PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup>\r\n</Project>\r\n"
            ),
        ];
        var path = _app.WriteBytes("App.csproj", original);

        var rewriter = new ProjectFileRewriter(path);
        rewriter.SetTargetFramework("net11.0\u0001");

        Assert.Throws<ArgumentException>(() => rewriter.PlanEdits(TestContext.Current.CancellationToken));

        Assert.Equal(original, _app.ReadBytes("App.csproj"));
    }

    private string WriteConvertibleProject() =>
        _app.Write(
            "App.csproj",
            """
            <Project><PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup>
              <ItemGroup>
                <PackageReference Include="Altinn.App.Api" Version="9.0.0-preview.7" />
                <PackageReference Include="Altinn.App.Core" Version="9.0.0-preview.7" />
                <PackageReference Include="Other.Package" Version="1.0.0" />
              </ItemGroup>
            </Project>
            """
        );

    [Theory]
    [InlineData("swashbuckle.aspnetcore", "Swashbuckle.AspNetCore")]
    [InlineData("microsoft.extensions.logging.debug", "Microsoft.Extensions.Logging.Debug")]
    public void RemovePackageReference_MatchesNuGetIdsCaseInsensitively(string declared, string requested)
    {
        var path = _app.Write(
            "App.csproj",
            $"<Project><ItemGroup><PackageReference Include=\"{declared}\" Version=\"1.0.0\" /></ItemGroup></Project>"
        );
        var rewriter = new ProjectFileRewriter(path);
        Assert.True(rewriter.RemovePackageReference(requested));
        UpgradeWorkspace.ApplyDirect(rewriter.PlanEdits(TestContext.Current.CancellationToken));
        Assert.Empty(XDocument.Load(path).Descendants("PackageReference"));
    }

    [Theory]
    [InlineData("8.12.18", "8.12.18")]
    [InlineData("9.0.0-preview.16", "8.12.18")]
    public void Upgrade_MovesTheFiksClientToTheVersionOfApiAndCore(string appVersion, string fiksVersion)
    {
        var path = _app.Write(
            "App.csproj",
            $"""
            <Project><PropertyGroup><TargetFramework>net8.0</TargetFramework></PropertyGroup>
              <ItemGroup>
                <PackageReference Include="Altinn.App.Api" Version="{appVersion}" />
                <PackageReference Include="Altinn.App.Core" Version="{appVersion}" />
                <PackageReference Include="Altinn.App.Clients.Fiks" Version="{fiksVersion}" />
              </ItemGroup>
            </Project>
            """
        );

        UpgradeTo(path, "9.0.0-preview.16", preserveNewerPackageVersions: true);

        var doc = XDocument.Load(path);
        Assert.Equal("9.0.0-preview.16", VersionOf(doc, "Altinn.App.Api"));
        Assert.Equal("9.0.0-preview.16", VersionOf(doc, "Altinn.App.Core"));
        Assert.Equal("9.0.0-preview.16", VersionOf(doc, "Altinn.App.Clients.Fiks"));
    }

    [Fact]
    public void Upgrade_ReplacesPullRequestBuildsWithTheReleasedPackagesAndIsIdempotent()
    {
        const string prBuild = "8.12.0-pr.5532.remove-task-cleanup-storage-ta.e83ec041";
        var path = _app.Write(
            "App.csproj",
            $"""
            <Project><PropertyGroup><TargetFramework>net8.0</TargetFramework></PropertyGroup>
              <ItemGroup>
                <PackageReference Include="Altinn.App.Api.Experimental" Version="{prBuild}">
                  <CopyToOutputDirectory>lib\$(TargetFramework)\*.xml</CopyToOutputDirectory>
                </PackageReference>
                <PackageReference Include="Altinn.App.Core.Experimental" Version="{prBuild}" />
                <PackageReference Include="Altinn.App.Clients.Fiks.Experimental" Version="{prBuild}" />
                <PackageReference Include="Other.Package.Experimental" Version="1.0.0" />
              </ItemGroup>
            </Project>
            """
        );

        var replaced = UpgradeTo(path, "9.0.0-preview.16", preserveNewerPackageVersions: true);

        Assert.Equal(
            ["Altinn.App.Api.Experimental", "Altinn.App.Core.Experimental", "Altinn.App.Clients.Fiks.Experimental"],
            replaced.Select(build => build.Package)
        );
        Assert.All(replaced, build => Assert.Equal(prBuild, build.Version));
        var doc = XDocument.Load(path);
        Assert.Equal("9.0.0-preview.16", VersionOf(doc, "Altinn.App.Api"));
        Assert.Equal("9.0.0-preview.16", VersionOf(doc, "Altinn.App.Core"));
        Assert.Equal("9.0.0-preview.16", VersionOf(doc, "Altinn.App.Clients.Fiks"));
        Assert.Equal("1.0.0", VersionOf(doc, "Other.Package.Experimental"));
        Assert.Single(doc.Descendants("CopyToOutputDirectory"));
        var rewritten = _app.ReadBytes("App.csproj");

        Assert.Empty(UpgradeTo(path, "9.0.0-preview.16", preserveNewerPackageVersions: true));
        Assert.Equal(rewritten, _app.ReadBytes("App.csproj"));
    }

    [Fact]
    public void Upgrade_KeepsAPullRequestBuildThatAppliesWhereTheReleasedOneDoesNot()
    {
        var path = _app.Write(
            "App.csproj",
            """
            <Project><PropertyGroup><TargetFramework>net8.0</TargetFramework></PropertyGroup>
              <ItemGroup Condition="'$(Configuration)' == 'Debug'">
                <PackageReference Include="Altinn.App.Api" Version="8.12.18" />
              </ItemGroup>
              <ItemGroup Condition="'$(Configuration)' == 'Release'">
                <PackageReference Include="Altinn.App.Api.Experimental" Version="8.12.15-pr.6845.pdf-preview-v8.e2930d84" />
              </ItemGroup>
            </Project>
            """
        );

        UpgradeTo(path, "9.0.0-preview.16");

        var references = XDocument.Load(path).Descendants("PackageReference").ToList();
        Assert.Equal(2, references.Count);
        Assert.All(references, reference => Assert.Equal("Altinn.App.Api", reference.Attribute("Include")?.Value));
        Assert.All(references, reference => Assert.Equal("9.0.0-preview.16", reference.Attribute("Version")?.Value));
    }

    [Fact]
    public void Upgrade_MovesAPullRequestBuildsMetadataOntoTheReleasedReference()
    {
        var path = _app.Write(
            "App.csproj",
            """
            <Project><PropertyGroup><TargetFramework>net8.0</TargetFramework></PropertyGroup>
              <ItemGroup>
                <PackageReference Include="Altinn.App.Api" Version="8.12.18" />
                <PackageReference Include="Altinn.App.Api.Experimental" Version="8.12.15-pr.1" PrivateAssets="all" />
              </ItemGroup>
            </Project>
            """
        );

        var builds = UpgradeTo(path, "9.0.0-preview.16");

        var reference = Assert.Single(XDocument.Load(path).Descendants("PackageReference"));
        Assert.Equal("Altinn.App.Api", reference.Attribute("Include")?.Value);
        Assert.Equal("all", reference.Attribute("PrivateAssets")?.Value);
        Assert.Empty(Assert.Single(builds).LeftOut);
    }

    [Fact]
    public void Upgrade_MovesMetadataUnderAnotherConditionOntoTheReleasedReference()
    {
        var path = _app.Write(
            "App.csproj",
            """
            <Project><PropertyGroup><TargetFramework>net8.0</TargetFramework></PropertyGroup>
              <ItemGroup>
                <PackageReference Include="Altinn.App.Api" Version="8.12.18">
                  <PrivateAssets Condition="'$(TargetFramework)' == 'net10.0'">all</PrivateAssets>
                </PackageReference>
                <PackageReference Include="Altinn.App.Api.Experimental" Version="8.12.15-pr.1">
                  <PrivateAssets Condition="'$(TargetFramework)' == 'net11.0'">all</PrivateAssets>
                </PackageReference>
              </ItemGroup>
            </Project>
            """
        );

        UpgradeTo(path, "9.0.0-preview.16");

        var reference = Assert.Single(XDocument.Load(path).Descendants("PackageReference"));
        Assert.Equal(
            ["'$(TargetFramework)' == 'net10.0'", "'$(TargetFramework)' == 'net11.0'"],
            reference.Elements("PrivateAssets").Select(e => e.Attribute("Condition")?.Value)
        );
    }

    [Fact]
    public void Upgrade_LeavesOutMetadataTheReleasedReferenceSetsOtherwise()
    {
        var path = _app.Write(
            "App.csproj",
            """
            <Project><PropertyGroup><TargetFramework>net8.0</TargetFramework></PropertyGroup>
              <ItemGroup>
                <PackageReference Include="Altinn.App.Api" Version="8.12.18" Aliases="Released" />
                <PackageReference Include="Altinn.App.Api.Experimental" Version="8.12.15-pr.1" Aliases="Preview" />
              </ItemGroup>
            </Project>
            """
        );

        var builds = UpgradeTo(path, "9.0.0-preview.16");

        var reference = Assert.Single(XDocument.Load(path).Descendants("PackageReference"));
        Assert.Equal("Released", reference.Attribute("Aliases")?.Value);
        Assert.Equal(["Aliases=Preview"], Assert.Single(builds).LeftOut);
    }

    [Fact]
    public void Upgrade_SetsAVersionWrittenAsAnElement()
    {
        var path = _app.Write(
            "App.csproj",
            """
            <Project><PropertyGroup><TargetFramework>net8.0</TargetFramework></PropertyGroup>
              <ItemGroup>
                <PackageReference Include="Altinn.App.Api" Version="8.12.18" />
                <PackageReference Include="Altinn.App.Clients.Fiks.Experimental">
                  <Version>8.12.18-pr.1</Version>
                  <Version Condition="'$(Configuration)' == 'Release'">8.12.17-pr.2</Version>
                </PackageReference>
              </ItemGroup>
            </Project>
            """
        );

        UpgradeTo(path, "9.0.0-preview.16", preserveNewerPackageVersions: true);

        var fiks = Assert.Single(
            XDocument.Load(path).Descendants("PackageReference"),
            reference => reference.Attribute("Include")?.Value == "Altinn.App.Clients.Fiks"
        );
        Assert.Equal(["9.0.0-preview.16", "9.0.0-preview.16"], fiks.Elements("Version").Select(v => v.Value));
    }

    [Fact]
    public void Upgrade_DropsAPullRequestBuildBesideTheReleasedPackage()
    {
        var path = _app.Write(
            "App.csproj",
            """
            <Project><PropertyGroup><TargetFramework>net8.0</TargetFramework></PropertyGroup>
              <ItemGroup>
                <PackageReference Include="Altinn.App.Api" Version="8.12.18" />
                <PackageReference Include="Altinn.App.Api.Experimental" Version="8.12.15-pr.6845.pdf-preview-v8.e2930d84" />
              </ItemGroup>
            </Project>
            """
        );

        UpgradeTo(path, "9.0.0-preview.16");

        var reference = Assert.Single(XDocument.Load(path).Descendants("PackageReference"));
        Assert.Equal("Altinn.App.Api", reference.Attribute("Include")?.Value);
        Assert.Equal("9.0.0-preview.16", reference.Attribute("Version")?.Value);
    }

    [Fact]
    public void ConvertToProjectReferences_ConvertsTheFiksClientAndPullRequestBuilds()
    {
        var path = _app.Write(
            "App.csproj",
            """
            <Project><PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup>
              <ItemGroup>
                <PackageReference Include="Altinn.App.Api.Experimental" Version="8.12.0-pr.1.a" />
                <PackageReference Include="Altinn.App.Clients.Fiks" Version="8.12.18" />
              </ItemGroup>
            </Project>
            """
        );
        var packages = new[] { "Altinn.App.Api", "Altinn.App.Clients.Fiks" };
        foreach (var package in packages)
            _app.Write($"../src/App/backend/src/{package}/{package}.csproj", "<Project />");

        ConvertAndApply(path, _app.Root);

        var doc = XDocument.Load(path);
        Assert.Empty(doc.Descendants("PackageReference"));
        Assert.Equal(
            packages.Select(package =>
                Path.GetRelativePath(
                    Path.Combine(_app.Root, "App"),
                    Path.Combine(_app.Root, "src", "App", "backend", "src", package, package + ".csproj")
                )
            ),
            doc.Descendants("ProjectReference").Select(reference => reference.Attribute("Include")?.Value)
        );
    }

    [Fact]
    public void ConvertToProjectReferences_KeepsAReferenceUnderItsConditions()
    {
        var path = _app.Write(
            "App.csproj",
            """
            <Project><PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup>
              <ItemGroup>
                <PackageReference Include="Altinn.App.Api" Version="8.12.0" />
              </ItemGroup>
              <ItemGroup Condition="'$(Configuration)' == 'Release'">
                <PackageReference Include="Altinn.App.Clients.Fiks" Version="8.12.18" Condition="'$(UseFiks)' == 'true'" />
              </ItemGroup>
            </Project>
            """
        );
        foreach (var package in new[] { "Altinn.App.Api", "Altinn.App.Clients.Fiks" })
            _app.Write($"../src/App/backend/src/{package}/{package}.csproj", "<Project />");

        ConvertAndApply(path, _app.Root);

        var references = XDocument.Load(path).Descendants("ProjectReference").ToList();
        Assert.Null(references[0].Attribute("Condition"));
        Assert.Null(references[0].Parent?.Attribute("Condition"));
        Assert.Equal("'$(UseFiks)' == 'true'", references[1].Attribute("Condition")?.Value);
        Assert.Equal("'$(Configuration)' == 'Release'", references[1].Parent?.Attribute("Condition")?.Value);
    }

    [Fact]
    public void ConvertToProjectReferences_KeepsAliases()
    {
        var path = _app.Write(
            "App.csproj",
            """
            <Project><PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup>
              <ItemGroup>
                <PackageReference Include="Altinn.App.Api" Version="8.12.0" />
                <PackageReference Include="Altinn.App.Clients.Fiks" Version="8.12.18" Aliases="FiksClient">
                  <PrivateAssets>all</PrivateAssets>
                </PackageReference>
              </ItemGroup>
            </Project>
            """
        );
        foreach (var package in new[] { "Altinn.App.Api", "Altinn.App.Clients.Fiks" })
            _app.Write($"../src/App/backend/src/{package}/{package}.csproj", "<Project />");

        ConvertAndApply(path, _app.Root);

        var references = XDocument.Load(path).Descendants("ProjectReference").ToList();
        Assert.Null(references[0].Attribute("Aliases"));
        Assert.Equal("FiksClient", references[1].Attribute("Aliases")?.Value);
        Assert.Equal("all", references[1].Element("PrivateAssets")?.Value);
    }

    [Fact]
    public void ConvertToProjectReferences_KeepsAliasesOfAPullRequestBuildBesideTheReleasedReference()
    {
        var path = _app.Write(
            "App.csproj",
            """
            <Project><PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup>
              <ItemGroup>
                <PackageReference Include="Altinn.App.Api" Version="8.12.0" />
                <PackageReference Include="Altinn.App.Clients.Fiks" Version="8.12.18" />
                <PackageReference Include="Altinn.App.Clients.Fiks.Experimental" Version="8.12.18-pr.1" Aliases="FiksClient" />
              </ItemGroup>
            </Project>
            """
        );
        foreach (var package in new[] { "Altinn.App.Api", "Altinn.App.Clients.Fiks" })
            _app.Write($"../src/App/backend/src/{package}/{package}.csproj", "<Project />");

        var leftOut = ConvertAndApply(path, _app.Root);

        var references = XDocument.Load(path).Descendants("ProjectReference").ToList();
        Assert.Equal(2, references.Count);
        Assert.Equal("global,FiksClient", references[1].Attribute("Aliases")?.Value);
        Assert.Empty(leftOut);
    }

    [Theory]
    [InlineData("")]
    [InlineData(" Condition=\"'$(Configuration)' == '$(Other)'\"")]
    public void Upgrade_LeavesOutMetadataWhoseConditionOverlapsTheReleasedReferences(string condition)
    {
        var path = _app.Write(
            "App.csproj",
            $$"""
            <Project><PropertyGroup><TargetFramework>net8.0</TargetFramework></PropertyGroup>
              <ItemGroup>
                <PackageReference Include="Altinn.App.Api" Version="8.12.18">
                  <Aliases Condition="'$(Configuration)' == 'Release'">Released</Aliases>
                </PackageReference>
                <PackageReference Include="Altinn.App.Api.Experimental" Version="8.12.15-pr.1">
                  <Aliases{{condition}}>Preview</Aliases>
                </PackageReference>
              </ItemGroup>
            </Project>
            """
        );

        var builds = UpgradeTo(path, "9.0.0-preview.16");

        var reference = Assert.Single(XDocument.Load(path).Descendants("PackageReference"));
        Assert.Equal(["Released"], reference.Elements("Aliases").Select(e => e.Value));
        Assert.Single(Assert.Single(builds).LeftOut);
    }

    [Fact]
    public void Upgrade_ReportsTheVersionOfTheReleasedReferenceAPullRequestBuildJoins()
    {
        var path = _app.Write(
            "App.csproj",
            """
            <Project><PropertyGroup><TargetFramework>net8.0</TargetFramework></PropertyGroup>
              <ItemGroup>
                <PackageReference Include="Altinn.App.Api" Version="9.1.0-preview.1" />
                <PackageReference Include="Altinn.App.Api.Experimental" Version="9.0.0-preview.16-pr.1" />
              </ItemGroup>
            </Project>
            """
        );

        var builds = UpgradeTo(path, "9.0.0", preserveNewerPackageVersions: true);

        Assert.Equal("9.1.0-preview.1", Assert.Single(builds).ReleasedVersion);
    }

    [Theory]
    [InlineData("")]
    [InlineData(" Condition=\"'$(Configuration)' == 'Debug'\"")]
    public void PullRequestBuildsOverlappingReleasedReferences_FindsAPullRequestBuildThatCanApplyWithTheReleasedOne(
        string releasedCondition
    )
    {
        var path = _app.Write(
            "App.csproj",
            $$"""
            <Project><PropertyGroup><TargetFramework>net8.0</TargetFramework></PropertyGroup>
              <ItemGroup{{releasedCondition}}>
                <PackageReference Include="Altinn.App.Api" Version="8.12.18" />
              </ItemGroup>
              <ItemGroup Condition="'$(Configuration)' == 'Release' or '$(Configuration)' == 'Debug'">
                <PackageReference Include="Altinn.App.Api.Experimental" Version="8.12.15-pr.1" />
              </ItemGroup>
            </Project>
            """
        );

        var overlapping = new ProjectFileRewriter(path).PullRequestBuildsOverlappingReleasedReferences();

        Assert.Equal(["Altinn.App.Api.Experimental"], overlapping);
    }

    [Fact]
    public void PullRequestBuildsOverlappingReleasedReferences_LeavesOutOneThatAppliesWhereTheReleasedOneDoesNot()
    {
        var path = _app.Write(
            "App.csproj",
            """
            <Project><PropertyGroup><TargetFramework>net8.0</TargetFramework></PropertyGroup>
              <ItemGroup Condition="'$(Configuration)' == 'Debug'">
                <PackageReference Include="Altinn.App.Api" Version="8.12.18" />
              </ItemGroup>
              <ItemGroup Condition="'$(Configuration)' == 'Release'">
                <PackageReference Include="Altinn.App.Api.Experimental" Version="8.12.15-pr.1" />
              </ItemGroup>
              <ItemGroup>
                <PackageReference Include="Altinn.App.Clients.Fiks" Version="8.12.18" />
                <PackageReference Include="Altinn.App.Clients.Fiks.Experimental" Version="8.12.18-pr.1" />
              </ItemGroup>
            </Project>
            """
        );

        var overlapping = new ProjectFileRewriter(path).PullRequestBuildsOverlappingReleasedReferences();

        Assert.Empty(overlapping);
    }

    [Theory]
    [InlineData("12", "12.0")]
    [InlineData("1", "01")]
    [InlineData("1.0", "1.0.0")]
    public void Upgrade_LeavesOutMetadataUnderANumberMSBuildReadsAsTheReleasedReferences(
        string released,
        string pullRequest
    )
    {
        var path = _app.Write(
            "App.csproj",
            $$"""
            <Project><PropertyGroup><TargetFramework>net8.0</TargetFramework></PropertyGroup>
              <ItemGroup>
                <PackageReference Include="Altinn.App.Api" Version="8.12.18">
                  <PrivateAssets Condition="'$(LangVersion)' == '{{released}}'">all</PrivateAssets>
                </PackageReference>
                <PackageReference Include="Altinn.App.Api.Experimental" Version="8.12.15-pr.1">
                  <PrivateAssets Condition="'$(LangVersion)' == '{{pullRequest}}'">none</PrivateAssets>
                </PackageReference>
              </ItemGroup>
            </Project>
            """
        );

        var builds = UpgradeTo(path, "9.0.0-preview.16");

        var reference = Assert.Single(XDocument.Load(path).Descendants("PackageReference"));
        Assert.Equal(["all"], reference.Elements("PrivateAssets").Select(e => e.Value));
        Assert.Single(Assert.Single(builds).LeftOut);
    }

    [Fact]
    public void Upgrade_KeepsTheReleasedReferencesTypesInTheGlobalNamespaceBesideAMovedAlias()
    {
        var path = _app.Write(
            "App.csproj",
            """
            <Project><PropertyGroup><TargetFramework>net8.0</TargetFramework></PropertyGroup>
              <ItemGroup>
                <PackageReference Include="Altinn.App.Api" Version="8.12.18" />
                <PackageReference Include="Altinn.App.Api.Experimental" Version="8.12.15-pr.1" Aliases="Preview" />
              </ItemGroup>
            </Project>
            """
        );

        UpgradeTo(path, "9.0.0-preview.16");

        var reference = Assert.Single(XDocument.Load(path).Descendants("PackageReference"));
        Assert.Equal("global,Preview", reference.Attribute("Aliases")?.Value);
    }

    [Fact]
    public void Upgrade_KeepsANewerVersionUnderAConditionOfItsOwn()
    {
        var path = _app.Write(
            "App.csproj",
            """
            <Project><PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup>
              <ItemGroup>
                <PackageReference Include="Altinn.App.Api">
                  <Version>9.0.0-preview.10</Version>
                  <Version Condition="'$(Configuration)' == 'Release'">9.1.0</Version>
                </PackageReference>
              </ItemGroup>
            </Project>
            """
        );

        UpgradeTo(path, "9.0.0-preview.16", preserveNewerPackageVersions: true);

        Assert.Equal(
            ["9.0.0-preview.16", "9.1.0"],
            XDocument.Load(path).Descendants("Version").Select(version => version.Value)
        );
    }

    [Theory]
    [InlineData("!=", "==")]
    [InlineData("==", "!=")]
    public void PullRequestBuildsOverlappingReleasedReferences_LeavesOutOneUnderTheOppositeComparison(
        string released,
        string pullRequest
    )
    {
        var path = _app.Write(
            "App.csproj",
            $$"""
            <Project><PropertyGroup><TargetFramework>net8.0</TargetFramework></PropertyGroup>
              <ItemGroup Condition="'$(UseExperimentalPackageId)' {{released}} 'true'">
                <PackageReference Include="Altinn.App.Api" Version="8.12.18" />
              </ItemGroup>
              <ItemGroup Condition="'$(UseExperimentalPackageId)' {{pullRequest}} 'true'">
                <PackageReference Include="Altinn.App.Api.Experimental" Version="8.12.15-pr.1" />
              </ItemGroup>
            </Project>
            """
        );

        Assert.Empty(new ProjectFileRewriter(path).PullRequestBuildsOverlappingReleasedReferences());
    }

    [Theory]
    [InlineData("!=", "!= 'false'")]
    [InlineData("!=", "== 'false'")]
    public void PullRequestBuildsOverlappingReleasedReferences_FindsOneUnderAComparisonThatCanHoldWithTheReleasedOnes(
        string released,
        string pullRequest
    )
    {
        var pullRequestCondition = pullRequest.Contains('\'') ? pullRequest : $"{pullRequest} 'true'";
        var path = _app.Write(
            "App.csproj",
            $$"""
            <Project><PropertyGroup><TargetFramework>net8.0</TargetFramework></PropertyGroup>
              <ItemGroup Condition="'$(UseExperimentalPackageId)' {{released}} 'true'">
                <PackageReference Include="Altinn.App.Api" Version="8.12.18" />
              </ItemGroup>
              <ItemGroup Condition="'$(UseExperimentalPackageId)' {{pullRequestCondition}}">
                <PackageReference Include="Altinn.App.Api.Experimental" Version="8.12.15-pr.1" />
              </ItemGroup>
            </Project>
            """
        );

        Assert.Equal(
            ["Altinn.App.Api.Experimental"],
            new ProjectFileRewriter(path).PullRequestBuildsOverlappingReleasedReferences()
        );
    }
}
