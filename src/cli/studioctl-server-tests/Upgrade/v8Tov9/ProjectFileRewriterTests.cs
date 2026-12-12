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
        FileInstallation.ApplyAll(rewriter.PlanEdits(TestContext.Current.CancellationToken));
    }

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
        Assert.Throws<IOException>(() => FileInstallation.ApplyAll(edits));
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
        ProjectChecks InspectProject()
        {
            var fixture = TestApp.Empty().WithFile(AppPaths.Project, _app.ReadBytes(AppPaths.ProjectFileName));
            return new ProjectChecks(TestAppSource.Describe(fixture));
        }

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
        ProjectChecks ReadProject() =>
            new(
                TestAppSource.Describe(
                    TestApp.Empty().WithFile(AppPaths.Project, _app.ReadBytes(AppPaths.ProjectFileName))
                )
            );

        Assert.True(ReadProject().SupportedSourceVersion());
        UpgradeAndApply(path, "net11.0");

        var packages = XDocument.Load(path).Descendants("PackageReference").ToArray();
        Assert.Equal("9.0.5", packages[0].Attribute(api)?.Value);
        Assert.Equal("9.0.5", packages[1].Attribute(core)?.Value);
        Assert.All(packages, p => Assert.Equal(2, p.Attributes().Count()));
        Assert.Equal("PreserveNewest", packages[0].Element("CopyToOutputDirectory")?.Value);
        Assert.True(ReadProject().IsTargetVersion());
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
        FileInstallation.ApplyAll(rewriter.PlanEdits(TestContext.Current.CancellationToken));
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
        FileInstallation.ApplyAll(rewriter.PlanEdits(TestContext.Current.CancellationToken));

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
        FileInstallation.ApplyAll(rewriter.PlanEdits(TestContext.Current.CancellationToken));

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
        FileInstallation.ApplyAll(rewriter.PlanEdits(TestContext.Current.CancellationToken));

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
        FileInstallation.ApplyAll(rewriter.PlanEdits(TestContext.Current.CancellationToken));
        Assert.Empty(XDocument.Load(path).Descendants("PackageReference"));
    }
}
