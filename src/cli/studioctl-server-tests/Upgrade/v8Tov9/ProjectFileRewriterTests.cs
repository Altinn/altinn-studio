using System.Text;
using System.Xml.Linq;
using Altinn.Studio.Cli.Upgrade.ProjectFile;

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

    [Theory]
    [InlineData("[8.11.3]")]
    [InlineData("[8.0,9.0)")]
    [InlineData("8.*")]
    public async Task Upgrade_NormalizesNuGetRangeSyntax_ToPlainTargetVersion(string sourceVersion)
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

        await new ProjectFileRewriter(csproj, targetVersion: "9.0.5", targetFramework: "net11.0").Upgrade(
            cancellationToken: TestContext.Current.CancellationToken
        );

        var doc = XDocument.Load(csproj);
        // The range/bracket syntax must be fully replaced, not merely widened or left in place -
        // a leftover "[9.0.5]" or "[8.0,9.0)" would still restore, but would silently re-trigger
        // the same "not a supported source version" gate on the *next* upgrade attempt.
        Assert.Equal("9.0.5", VersionOf(doc, "Altinn.App.Api"));
        Assert.Equal("9.0.5", VersionOf(doc, "Altinn.App.Core"));
        Assert.Equal("net11.0", doc.Descendants("TargetFramework").Single().Value);
    }

    [Fact]
    public async Task Upgrade_LeavesAltinnAppCoreUndeclared_WhenOnlyApiWasPresent()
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

        await new ProjectFileRewriter(csproj, targetVersion: "9.0.5", targetFramework: "net10.0").Upgrade(
            cancellationToken: TestContext.Current.CancellationToken
        );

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
    public async Task Upgrade_AlwaysBumpsExplicitCoreReference_RegardlessOfSourceVersion()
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

        await new ProjectFileRewriter(csproj, targetVersion: "9.0.5", targetFramework: "net10.0").Upgrade(
            cancellationToken: TestContext.Current.CancellationToken
        );

        var doc = XDocument.Load(csproj);
        Assert.Equal("9.0.5", VersionOf(doc, "Altinn.App.Api"));
        Assert.Equal("9.0.5", VersionOf(doc, "Altinn.App.Core"));
    }

    [Fact]
    public async Task SetTargetFramework_UpdatesTheFrameworkAndIsIdempotent()
    {
        var path = _app.Write(
            "App.csproj",
            "<Project><PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup></Project>"
        );

        await new ProjectFileRewriter(path, targetFramework: "net11.0").SetTargetFramework(
            TestContext.Current.CancellationToken
        );
        Assert.Equal("net11.0", XDocument.Load(path).Descendants("TargetFramework").Single().Value);

        var rewritten = await File.ReadAllBytesAsync(path, TestContext.Current.CancellationToken);
        await new ProjectFileRewriter(path, targetFramework: "net11.0").SetTargetFramework(
            TestContext.Current.CancellationToken
        );
        Assert.Equal(rewritten, await File.ReadAllBytesAsync(path, TestContext.Current.CancellationToken));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SetTargetFramework_WritesUtf8WithoutByteOrderMark(bool hadBom)
    {
        var content = Encoding.UTF8.GetBytes(
            "<Project><PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup></Project>"
        );
        var path = _app.WriteBytes("App.csproj", hadBom ? [.. Encoding.UTF8.Preamble, .. content] : content);

        await new ProjectFileRewriter(path, targetFramework: "net11.0").SetTargetFramework(
            TestContext.Current.CancellationToken
        );

        var rewritten = _app.ReadBytes("App.csproj");
        Assert.False(rewritten.AsSpan().StartsWith(Encoding.UTF8.Preamble));
        Assert.Equal("net11.0", XDocument.Load(path).Descendants("TargetFramework").Single().Value);
    }

    [Theory]
    [InlineData("9.0.0-preview.7", "9.0.0-preview.9", "9.0.0-preview.8", "9.0.0-preview.9")]
    [InlineData("9.0.0-preview.9", "9.0.0-preview.7", "9.0.0-preview.9", "9.0.0-preview.8")]
    [InlineData("[9.0.0-preview.9]", "9.0.0-preview.7", "[9.0.0-preview.9]", "9.0.0-preview.8")]
    public async Task Upgrade_RaisesOlderReferencesPreservesNewerPinsAndIsIdempotent(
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

        await new ProjectFileRewriter(path, targetVersion: "9.0.0-preview.8", targetFramework: "net11.0").Upgrade(
            preserveNewerPackageVersions: true,
            cancellationToken: TestContext.Current.CancellationToken
        );

        var doc = XDocument.Load(path);
        Assert.Equal("net11.0", doc.Descendants("TargetFramework").Single().Value);
        Assert.Equal(expectedApi, VersionOf(doc, "Altinn.App.Api"));
        Assert.Equal(expectedCore, VersionOf(doc, "Altinn.App.Core"));
        var rewritten = _app.ReadBytes("App.csproj");

        await new ProjectFileRewriter(path, targetVersion: "9.0.0-preview.8", targetFramework: "net11.0").Upgrade(
            preserveNewerPackageVersions: true,
            cancellationToken: TestContext.Current.CancellationToken
        );

        Assert.Equal(rewritten, _app.ReadBytes("App.csproj"));
    }

    [Fact]
    public async Task ConvertToProjectReferences_UpdatesFrameworkKeepsOtherPackagesAndIsIdempotent()
    {
        var path = WriteConvertibleProject();
        var packages = new[] { "Altinn.App.Api", "Altinn.App.Core" };
        foreach (var package in packages)
            _app.Write($"../src/App/backend/src/{package}/{package}.csproj", "<Project />");

        await new ProjectFileRewriter(path, targetFramework: "net11.0").ConvertToProjectReferences(
            _app.Root,
            TestContext.Current.CancellationToken
        );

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

        await new ProjectFileRewriter(path, targetFramework: "net11.0").ConvertToProjectReferences(
            _app.Root,
            TestContext.Current.CancellationToken
        );

        Assert.Equal(rewritten, _app.ReadBytes("App.csproj"));
    }

    [Fact]
    public async Task ConvertToProjectReferences_MissingSourceProjectPreservesFrameworkAndReferences()
    {
        var path = WriteConvertibleProject();
        _app.Write("../src/App/backend/src/Altinn.App.Core/Altinn.App.Core.csproj", "<Project />");
        var original = _app.ReadBytes("App.csproj");

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            new ProjectFileRewriter(path, targetFramework: "net11.0").ConvertToProjectReferences(
                _app.Root,
                TestContext.Current.CancellationToken
            )
        );

        Assert.Contains("Altinn.App.Api.csproj", exception.Message, StringComparison.Ordinal);
        Assert.Equal(original, _app.ReadBytes("App.csproj"));
    }

    [Fact]
    public async Task Upgrade_CancellationPreservesFrameworkAndReferences()
    {
        var path = WriteConvertibleProject();
        var original = _app.ReadBytes("App.csproj");
        using var cancellation = new CancellationTokenSource();
        await cancellation.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            new ProjectFileRewriter(path, targetVersion: "9.0.0-preview.8", targetFramework: "net11.0").Upgrade(
                cancellationToken: cancellation.Token
            )
        );

        Assert.Equal(original, _app.ReadBytes("App.csproj"));
    }

    [Fact]
    public async Task SetTargetFramework_SerializationFailureRestoresOriginalBytes()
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

        // XmlWriter rejects this character after opening the output file.
        await Assert.ThrowsAsync<ArgumentException>(() =>
            new ProjectFileRewriter(path, targetFramework: "net11.0\u0001").SetTargetFramework(
                TestContext.Current.CancellationToken
            )
        );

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
    public async Task RemovePackageReference_MatchesNuGetIdsCaseInsensitively(string declared, string requested)
    {
        var path = _app.Write(
            "App.csproj",
            $"<Project><ItemGroup><PackageReference Include=\"{declared}\" Version=\"1.0.0\" /></ItemGroup></Project>"
        );
        Assert.True(await new ProjectFileRewriter(path).RemovePackageReference(requested));
        Assert.Empty(XDocument.Load(path).Descendants("PackageReference"));
    }

    [Theory]
    [InlineData("8.12.18", "8.12.18")]
    [InlineData("9.0.0-preview.16", "8.12.18")]
    public async Task Upgrade_MovesTheFiksClientToTheVersionOfApiAndCore(string appVersion, string fiksVersion)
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

        await new ProjectFileRewriter(path, targetVersion: "9.0.0-preview.16", targetFramework: "net11.0").Upgrade(
            preserveNewerPackageVersions: true,
            cancellationToken: TestContext.Current.CancellationToken
        );

        var doc = XDocument.Load(path);
        Assert.Equal("9.0.0-preview.16", VersionOf(doc, "Altinn.App.Api"));
        Assert.Equal("9.0.0-preview.16", VersionOf(doc, "Altinn.App.Core"));
        Assert.Equal("9.0.0-preview.16", VersionOf(doc, "Altinn.App.Clients.Fiks"));
    }

    [Fact]
    public async Task Upgrade_ReplacesPullRequestBuildsWithTheReleasedPackagesAndIsIdempotent()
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

        var replaced = await new ProjectFileRewriter(
            path,
            targetVersion: "9.0.0-preview.16",
            targetFramework: "net11.0"
        ).Upgrade(preserveNewerPackageVersions: true, cancellationToken: TestContext.Current.CancellationToken);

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

        Assert.Empty(
            await new ProjectFileRewriter(path, targetVersion: "9.0.0-preview.16", targetFramework: "net11.0").Upgrade(
                preserveNewerPackageVersions: true,
                cancellationToken: TestContext.Current.CancellationToken
            )
        );
        Assert.Equal(rewritten, _app.ReadBytes("App.csproj"));
    }

    [Fact]
    public async Task Upgrade_KeepsAPullRequestBuildThatAppliesWhereTheReleasedOneDoesNot()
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

        await new ProjectFileRewriter(path, targetVersion: "9.0.0-preview.16", targetFramework: "net11.0").Upgrade(
            cancellationToken: TestContext.Current.CancellationToken
        );

        var references = XDocument.Load(path).Descendants("PackageReference").ToList();
        Assert.Equal(2, references.Count);
        Assert.All(references, reference => Assert.Equal("Altinn.App.Api", reference.Attribute("Include")?.Value));
        Assert.All(references, reference => Assert.Equal("9.0.0-preview.16", reference.Attribute("Version")?.Value));
    }

    [Fact]
    public async Task Upgrade_MovesAPullRequestBuildsMetadataOntoTheReleasedReference()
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

        var builds = await new ProjectFileRewriter(
            path,
            targetVersion: "9.0.0-preview.16",
            targetFramework: "net11.0"
        ).Upgrade(cancellationToken: TestContext.Current.CancellationToken);

        var reference = Assert.Single(XDocument.Load(path).Descendants("PackageReference"));
        Assert.Equal("Altinn.App.Api", reference.Attribute("Include")?.Value);
        Assert.Equal("all", reference.Attribute("PrivateAssets")?.Value);
        Assert.Empty(Assert.Single(builds).LeftOut);
    }

    [Fact]
    public async Task Upgrade_MovesMetadataUnderAnotherConditionOntoTheReleasedReference()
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

        await new ProjectFileRewriter(path, targetVersion: "9.0.0-preview.16", targetFramework: "net11.0").Upgrade(
            cancellationToken: TestContext.Current.CancellationToken
        );

        var reference = Assert.Single(XDocument.Load(path).Descendants("PackageReference"));
        Assert.Equal(
            ["'$(TargetFramework)' == 'net10.0'", "'$(TargetFramework)' == 'net11.0'"],
            reference.Elements("PrivateAssets").Select(e => e.Attribute("Condition")?.Value)
        );
    }

    [Fact]
    public async Task Upgrade_LeavesOutMetadataTheReleasedReferenceSetsOtherwise()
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

        var builds = await new ProjectFileRewriter(
            path,
            targetVersion: "9.0.0-preview.16",
            targetFramework: "net11.0"
        ).Upgrade(cancellationToken: TestContext.Current.CancellationToken);

        var reference = Assert.Single(XDocument.Load(path).Descendants("PackageReference"));
        Assert.Equal("Released", reference.Attribute("Aliases")?.Value);
        Assert.Equal(["Aliases=Preview"], Assert.Single(builds).LeftOut);
    }

    [Fact]
    public async Task Upgrade_SetsAVersionWrittenAsAnElement()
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

        await new ProjectFileRewriter(path, targetVersion: "9.0.0-preview.16", targetFramework: "net11.0").Upgrade(
            preserveNewerPackageVersions: true,
            cancellationToken: TestContext.Current.CancellationToken
        );

        var fiks = Assert.Single(
            XDocument.Load(path).Descendants("PackageReference"),
            reference => reference.Attribute("Include")?.Value == "Altinn.App.Clients.Fiks"
        );
        Assert.Equal(["9.0.0-preview.16", "9.0.0-preview.16"], fiks.Elements("Version").Select(v => v.Value));
    }

    [Fact]
    public async Task Upgrade_DropsAPullRequestBuildBesideTheReleasedPackage()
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

        await new ProjectFileRewriter(path, targetVersion: "9.0.0-preview.16", targetFramework: "net11.0").Upgrade(
            cancellationToken: TestContext.Current.CancellationToken
        );

        var reference = Assert.Single(XDocument.Load(path).Descendants("PackageReference"));
        Assert.Equal("Altinn.App.Api", reference.Attribute("Include")?.Value);
        Assert.Equal("9.0.0-preview.16", reference.Attribute("Version")?.Value);
    }

    [Fact]
    public async Task ConvertToProjectReferences_ConvertsTheFiksClientAndPullRequestBuilds()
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

        await new ProjectFileRewriter(path, targetFramework: "net11.0").ConvertToProjectReferences(
            _app.Root,
            TestContext.Current.CancellationToken
        );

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
    public async Task ConvertToProjectReferences_KeepsAReferenceUnderItsConditions()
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

        await new ProjectFileRewriter(path, targetFramework: "net11.0").ConvertToProjectReferences(
            _app.Root,
            TestContext.Current.CancellationToken
        );

        var references = XDocument.Load(path).Descendants("ProjectReference").ToList();
        Assert.Null(references[0].Attribute("Condition"));
        Assert.Null(references[0].Parent?.Attribute("Condition"));
        Assert.Equal("'$(UseFiks)' == 'true'", references[1].Attribute("Condition")?.Value);
        Assert.Equal("'$(Configuration)' == 'Release'", references[1].Parent?.Attribute("Condition")?.Value);
    }

    [Fact]
    public async Task ConvertToProjectReferences_KeepsAliases()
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

        await new ProjectFileRewriter(path, targetFramework: "net11.0").ConvertToProjectReferences(
            _app.Root,
            TestContext.Current.CancellationToken
        );

        var references = XDocument.Load(path).Descendants("ProjectReference").ToList();
        Assert.Null(references[0].Attribute("Aliases"));
        Assert.Equal("FiksClient", references[1].Attribute("Aliases")?.Value);
        Assert.Equal("all", references[1].Element("PrivateAssets")?.Value);
    }

    [Fact]
    public async Task ConvertToProjectReferences_KeepsAliasesOfAPullRequestBuildBesideTheReleasedReference()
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

        var leftOut = await new ProjectFileRewriter(path, targetFramework: "net11.0").ConvertToProjectReferences(
            _app.Root,
            TestContext.Current.CancellationToken
        );

        var references = XDocument.Load(path).Descendants("ProjectReference").ToList();
        Assert.Equal(2, references.Count);
        Assert.Equal("global,FiksClient", references[1].Attribute("Aliases")?.Value);
        Assert.Empty(leftOut);
    }

    [Theory]
    [InlineData("")]
    [InlineData(" Condition=\"'$(Configuration)' == '$(Other)'\"")]
    public async Task Upgrade_LeavesOutMetadataWhoseConditionOverlapsTheReleasedReferences(string condition)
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

        var builds = await new ProjectFileRewriter(
            path,
            targetVersion: "9.0.0-preview.16",
            targetFramework: "net11.0"
        ).Upgrade(cancellationToken: TestContext.Current.CancellationToken);

        var reference = Assert.Single(XDocument.Load(path).Descendants("PackageReference"));
        Assert.Equal(["Released"], reference.Elements("Aliases").Select(e => e.Value));
        Assert.Single(Assert.Single(builds).LeftOut);
    }

    [Fact]
    public async Task Upgrade_ReportsTheVersionOfTheReleasedReferenceAPullRequestBuildJoins()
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

        var builds = await new ProjectFileRewriter(path, targetVersion: "9.0.0", targetFramework: "net11.0").Upgrade(
            preserveNewerPackageVersions: true,
            cancellationToken: TestContext.Current.CancellationToken
        );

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

        var overlapping = new ProjectFileRewriter(
            path,
            targetVersion: "9.0.0-preview.16",
            targetFramework: "net11.0"
        ).PullRequestBuildsOverlappingReleasedReferences();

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

        var overlapping = new ProjectFileRewriter(
            path,
            targetVersion: "9.0.0-preview.16",
            targetFramework: "net11.0"
        ).PullRequestBuildsOverlappingReleasedReferences();

        Assert.Empty(overlapping);
    }

    [Theory]
    [InlineData("12", "12.0")]
    [InlineData("1", "01")]
    [InlineData("1.0", "1.0.0")]
    public async Task Upgrade_LeavesOutMetadataUnderANumberMSBuildReadsAsTheReleasedReferences(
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

        var builds = await new ProjectFileRewriter(
            path,
            targetVersion: "9.0.0-preview.16",
            targetFramework: "net11.0"
        ).Upgrade(cancellationToken: TestContext.Current.CancellationToken);

        var reference = Assert.Single(XDocument.Load(path).Descendants("PackageReference"));
        Assert.Equal(["all"], reference.Elements("PrivateAssets").Select(e => e.Value));
        Assert.Single(Assert.Single(builds).LeftOut);
    }

    [Fact]
    public async Task Upgrade_KeepsTheReleasedReferencesTypesInTheGlobalNamespaceBesideAMovedAlias()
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

        await new ProjectFileRewriter(path, targetVersion: "9.0.0-preview.16", targetFramework: "net11.0").Upgrade(
            cancellationToken: TestContext.Current.CancellationToken
        );

        var reference = Assert.Single(XDocument.Load(path).Descendants("PackageReference"));
        Assert.Equal("global,Preview", reference.Attribute("Aliases")?.Value);
    }

    [Fact]
    public async Task Upgrade_KeepsANewerVersionUnderAConditionOfItsOwn()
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

        await new ProjectFileRewriter(path, targetVersion: "9.0.0-preview.16", targetFramework: "net11.0").Upgrade(
            preserveNewerPackageVersions: true,
            cancellationToken: TestContext.Current.CancellationToken
        );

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
