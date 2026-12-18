using Altinn.Studio.Cli.Upgrade;
using Altinn.Studio.Cli.Upgrade.V8ToV9;
using Altinn.Studio.Common.AppTesting;
using Altinn.Studio.Common.Domain;
using Altinn.Studio.Common.Domain.App;
using Microsoft.CodeAnalysis.CSharp;
using NuGet.Versioning;

namespace Studioctl.Tests.Upgrade;

public sealed class RestoreResultTests
{
    [Fact]
    public void AWarningAboutADowngradeNamesThePackageThatRequiresTheHigherVersion()
    {
        var result = RestoreResult.Read(
            """
            {
              "targets": {
                "net11.0": {
                  "Example/1.0.0": {"type":"package","dependencies":{"Dependency":"[2.1.0, 3.0.0)"}},
                  "Dependency/2.0.0": {"type":"package"}
                }
              },
              "logs":[
                {"level":"Warning","code":"NU1605","libraryId":"dependency","message":"A localized diagnostic"},
                {"level":"Warning","code":"NU1902","message":"An unrelated warning"}
              ]
            }
            """u8.ToArray()
        );

        Assert.Equal(NuGetVersion.Parse("2.1.0"), result.Minimums["dependency"]);
        Assert.Contains("NU1605", result.Error);
        Assert.Contains("Example/1.0.0 requires Dependency [2.1.0, 3.0.0)", result.Error);
        Assert.DoesNotContain("NU1902", result.Error);
    }

    [Fact]
    public void LostDependenciesNameTheReferenceThatBroughtThemInOnceAndSkipRetiredBranches()
    {
        var before = RestoreResult.Read(
            """
            {
              "project":{"frameworks":{"net8.0":{"dependencies":{"Client":{},"Altinn.App.Api":{},"Swashbuckle.AspNetCore":{}}}}},
              "targets":{"net8.0":{
                "Client/1":{"type":"package","dependencies":{"Feature":"1","StillHere":"1","Altinn.App.Core":"8"}},
                "Feature/1":{"type":"package","dependencies":{"Shared":"1"}},
                "Shared/1":{"type":"package"},
                "Leaf/1":{"type":"package"},
                "StillHere/1":{"type":"package","dependencies":{"FEATURE":"1","Leaf":"1"}},
                "Altinn.App.Api/8":{"type":"package","dependencies":{"Old":"1","Feature":"1"}},
                "Altinn.App.Core/8":{"type":"package","dependencies":{"Old":"1"}},
                "Old/1":{"type":"package"},
                "Swashbuckle.AspNetCore/1":{"type":"package","dependencies":{"Unused":"1"}},
                "Unused/1":{"type":"package"}
              }}
            }
            """u8.ToArray()
        );
        var after = RestoreResult.Read(
            """
            {"targets":{"net11.0":{
              "Client/2":{"type":"package"},
              "stillhere/2":{"type":"package","compile":{"lib/net11.0/StillHere.dll":{}}}
            }}}
            """u8.ToArray()
        );

        var graph = Assert.IsType<ResolvedPackages>(before.Packages);
        var used = graph.Dependencies.Keys.ToLookup(id => id, id => $"{id}.dll", StringComparer.OrdinalIgnoreCase);
        var warnings = V9Packages
            .LostDependencies(
                new PackageUsage(graph, used),
                Assert.IsType<ResolvedPackages>(after.Packages),
                AppPath.Parse(AppPaths.Project),
                TestContext.Current.CancellationToken
            )
            .ToList();

        Assert.Equal(["Feature", "Leaf"], warnings.Select(f => f.Evidence.Single().Symbol));
        Assert.All(warnings, f => Assert.Equal(FindingKind.Warning, f.Kind));
        Assert.Contains("Feature through Client.", warnings[0].Message);
        Assert.Contains("Leaf through Client -> StillHere.", warnings[1].Message);
        Assert.Contains("add a package reference", warnings[1].Message);
    }

    [Fact]
    public void OnlyAPackageTheResultLacksReportsTheAssembliesNothingElseProvides()
    {
        var before = RestoreResult.Read(
            """
            {
              "project":{"frameworks":{"net8.0":{"dependencies":{"Client":{}}}}},
              "targets":{"net8.0":{
                "Client/1":{"type":"package","dependencies":{"Gone":"1","Original":"1","Retained":"1"}},
                "Gone/1":{"type":"package"},
                "Original/1":{"type":"package"},
                "Retained/1":{"type":"package"}
              }}
            }
            """u8.ToArray()
        );
        var after = RestoreResult.Read(
            """
            {"targets":{"net11.0":{
              "Client/2":{"type":"package","dependencies":{"Replacement":"2","Retained":"2"}},
              "Replacement/2":{"type":"package","compile":{"lib/net11.0/models.dll":{}}},
              "Retained/2":{"type":"package","compile":{"ref/net11.0/Helpers.dll":{}}}
            }}}
            """u8.ToArray()
        );
        (string Package, string File)[] assemblies =
        [
            ("Gone", "Gone.dll"),
            ("Original", "Models.dll"),
            ("Retained", "Helpers.dll"),
            ("Retained", "Types.dll"),
            ("Retained", "Extensions.dll"),
        ];
        var used = assemblies.ToLookup(asset => asset.Package, asset => asset.File, StringComparer.OrdinalIgnoreCase);

        var warnings = V9Packages.LostDependencies(
            new PackageUsage(Assert.IsType<ResolvedPackages>(before.Packages), used),
            Assert.IsType<ResolvedPackages>(after.Packages),
            AppPath.Parse(AppPaths.Project),
            TestContext.Current.CancellationToken
        );

        var warning = Assert.Single(warnings);
        Assert.Contains("Gone.dll from Gone through Client.", warning.Message);
    }

    [Fact]
    public void APackageTheResultStillHasIsNotLostWhenItsAssemblyIsRenamed()
    {
        var before = RestoreResult.Read(
            """
            {
              "project":{"frameworks":{"net8.0":{"dependencies":{"Client":{}}}}},
              "targets":{"net8.0":{
                "Client/1":{"type":"package","dependencies":{"Policy":"5"}},
                "Policy/5":{"type":"package","compile":{"lib/net8.0/Old.dll":{}}}
              }}
            }
            """u8.ToArray()
        );
        var after = RestoreResult.Read(
            """
            {"targets":{"net11.0":{
              "Client/2":{"type":"package","dependencies":{"Policy":"5"}},
              "Policy/5":{"type":"package","compile":{"lib/net11.0/New.dll":{}}}
            }}}
            """u8.ToArray()
        );
        (string Package, string File)[] assemblies = [("Policy", "Old.dll")];
        var used = assemblies.ToLookup(asset => asset.Package, asset => asset.File, StringComparer.OrdinalIgnoreCase);

        var warnings = V9Packages.LostDependencies(
            new PackageUsage(Assert.IsType<ResolvedPackages>(before.Packages), used),
            Assert.IsType<ResolvedPackages>(after.Packages),
            AppPath.Parse(AppPaths.Project),
            TestContext.Current.CancellationToken
        );

        Assert.Empty(warnings);
    }

    [Theory]
    [InlineData("public class App : LibraryType { }", false, true)]
    [InlineData("public class App : LibraryType { } public class Other : Missing { }", false, true)]
    [InlineData("public class App : LibraryType { }", true, false)]
    [InlineData("public class App { }", false, false)]
    [InlineData("public class App : ClientType { }", false, false)]
    [InlineData("public class App : Missing { }", false, false)]
    public void OnlyWarnWhenTheCodeUsesAnAssemblyTheUpgradeLoses(string code, bool providedByFramework, bool warn)
    {
        var before = RestoreResult.Read(
            """
            {
              "project":{"frameworks":{"net8.0":{"dependencies":{"Client":{}}}}},
              "packageFolders":{"packages/":{}},
              "libraries":{"Feature/1.0.0":{"path":"feature/1.0.0"}},
              "targets":{"net8.0":{
                "Client/1.0.0":{"type":"package","dependencies":{"Feature":"1.0.0"}},
                "Feature/1.0.0":{"type":"package","compile":{"ref/net8.0/Library.dll":{}}}
              }}
            }
            """u8.ToArray()
        );
        var after = RestoreResult.Read(
            providedByFramework
                ? """
                {
                  "project":{"frameworks":{"net11.0":{"packagesToPrune":{"feature":"(,11.0.32767]"}}}},
                  "targets":{"net11.0":{"Client/2.0.0":{"type":"package"}}}
                }
                """u8.ToArray()
                : """{"targets":{"net11.0":{"Client/2.0.0":{"type":"package"}}}}"""u8.ToArray()
        );
        var token = TestContext.Current.CancellationToken;
        var library = TestProject.Library(
            "Library",
            "public class LibraryType { }",
            TestProject.Runtime,
            Path.Join("packages", "feature", "1.0.0", "ref", "net8.0", "Library.dll")
        );
        var client = TestProject.Library(
            "Client",
            "public class ClientType { public LibraryType Create() => new LibraryType(); }",
            TestProject.Runtime.Append(library)
        );
        var compilation = TestProject
            .Referencing()
            .WithoutCode.AddReferences(library, client)
            .AddSyntaxTrees(CSharpSyntaxTree.ParseText(code, CSharpDocument.WithoutProject, cancellationToken: token));
        var original = PackageUsage.From(before.Packages, compilation, compilation.SyntaxTrees, token);
        Assert.NotNull(original);

        var warnings = V9Packages.LostDependencies(
            original,
            Assert.IsType<ResolvedPackages>(after.Packages),
            AppPath.Parse(AppPaths.Project),
            token
        );

        if (warn)
            Assert.Contains("Library.dll from Feature through Client.", Assert.Single(warnings).Message);
        else
            Assert.Empty(warnings);
    }

    [Fact]
    public async Task LockFilesKeepTheirLineEndingsAndBomWhenOnlyThoseChanged()
    {
        const string original = "{\r\n  \"version\": 1,\r\n  \"dependencies\": {}\r\n}";
        var path = AppPath.Parse("App/packages.lock.json");
        var app = AppSnapshot.Create([
            KeyValuePair.Create(AppPath.Parse(AppPaths.Project), new AppFileContent(TextContent.Empty)),
            KeyValuePair.Create(path, new AppFileContent(TextContent.From(original, hasBom: true))),
        ]);
        using var tools = new ToolFolder();

        var updates = await tools.Use(
            app,
            folder =>
            {
                File.WriteAllText(folder.File(path), original.ReplaceLineEndings("\n"));
                return Task.FromResult(Dotnet.UpdatedLockFiles(folder, app).ToList());
            },
            TestContext.Current.CancellationToken
        );

        Assert.Empty(updates);
    }

    [Fact]
    public async Task EachRestoreStartsWithTheLockFileOfItsSnapshot()
    {
        const string project = """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <TargetFramework>net10.0</TargetFramework>
                <RestorePackagesWithLockFile>true</RestorePackagesWithLockFile>
              </PropertyGroup>
            </Project>
            """;
        var app = TestApp
            .Empty()
            .WithFile("NuGet.Config", "<configuration><packageSources><clear /></packageSources></configuration>")
            .WithFile(AppPaths.Project, project);
        var token = TestContext.Current.CancellationToken;
        using var tools = new ToolFolder();
        var path = AppPath.Parse(AppPaths.Project);
        var lockFile = AppPath.Parse("App/packages.lock.json");

        await tools.Use(
            UpgradeRun.Snapshot(app),
            async folder =>
            {
                var restore = await Dotnet.Restore(folder, path, [], token);
                Assert.Null(restore.Error);
                return Assert.IsType<byte[]>(folder.Read(lockFile));
            },
            token
        );

        var next = app.WithFile(AppPaths.Project, project.Replace("true", "false", StringComparison.Ordinal));
        await tools.Use(
            UpgradeRun.Snapshot(next),
            async folder =>
            {
                var restore = await Dotnet.Restore(folder, path, [], token);
                Assert.Null(restore.Error);
                Assert.Null(folder.Read(lockFile));
                return restore;
            },
            token
        );
    }
}
