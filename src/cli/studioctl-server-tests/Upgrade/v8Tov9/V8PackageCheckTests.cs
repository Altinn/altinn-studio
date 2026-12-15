using Altinn.Studio.Cli.Upgrade.v8Tov9;

namespace Studioctl.Tests.Upgrade.v8Tov9;

public sealed class V8PackageCheckTests : IDisposable
{
    private readonly TempAppFolder _app = new();

    public void Dispose() => _app.Dispose();

    private string ProjectFile => Path.Combine(_app.Root, "App", "App.csproj");

    private void WriteProject(params (string Id, string Version)[] packages) =>
        _app.Write(
            "App.csproj",
            $"""
            <Project Sdk="Microsoft.NET.Sdk.Web">
              <ItemGroup>
            {string.Join(
                "\n",
                packages.Select(p => $"    <PackageReference Include=\"{p.Id}\" Version=\"{p.Version}\" />")
            )}
              </ItemGroup>
            </Project>
            """
        );

    /// <param name="asked">The versions the restored project asked for.</param>
    /// <param name="libraries">Each package, as name/version, with its dependencies as JSON.</param>
    private void WriteAssets(
        (string Id, string Range)[] asked,
        params (string Library, string Dependencies)[] libraries
    ) =>
        _app.Write(
            "obj/project.assets.json",
            $$"""
            {
              "version": 3,
              "targets": {
                "net11.0": {
                  {{string.Join(
                ",\n",
                libraries.Select(l => $"\"{l.Library}\": {{ \"type\": \"package\", \"dependencies\": {l.Dependencies} }}")
            )}}
                }
              },
              "project": {
                "frameworks": {
                  "net11.0": {
                    "dependencies": {
                      {{string.Join(
                ",\n",
                asked.Select(a => $"\"{a.Id}\": {{ \"target\": \"Package\", \"version\": \"{a.Range}\" }}")
            )}}
                    }
                  }
                }
              }
            }
            """
        );

    [Fact]
    public void ReportsAnAltinnAppPackageTheProjectHasOnV8()
    {
        WriteProject(
            ("Altinn.App.Api", "9.0.0"),
            ("Altinn.App.Core", "9.0.0"),
            ("Altinn.App.Clients.Fiks", "8.5.0"),
            ("Newtonsoft.Json", "8.0.1")
        );

        var (result, readRestore) = V8PackageCheck.Check(ProjectFile, readRestoreResult: false);

        Assert.Equal(
            [
                "Altinn.App.Clients.Fiks 8.5.0 in App.csproj is a v8 package. Move it to 9.0.0, the version of "
                    + "Altinn.App.Core, or remove it.",
            ],
            result.Todos
        );
        Assert.False(readRestore);
    }

    [Fact]
    public void SaysWhenTheBuildLeftNoRestoreToCheck()
    {
        WriteProject(("Altinn.App.Api", "9.0.0"), ("Altinn.App.Core", "9.0.0"));

        var message = Assert.Single(V8Tov9Upgrade.CheckV8Packages(ProjectFile, readRestoreResult: true).Messages);

        Assert.Equal("SKIP", message.Status);
        Assert.StartsWith("No Altinn.App package in App.csproj is on a v8 version. Run dotnet build", message.Text);
    }

    [Fact]
    public void ReportsAPackageThatDependsOnAV8AltinnAppPackage()
    {
        WriteProject(("Altinn.App.Core", "9.0.0"), ("Altinn.Codelists", "2.0.0"));
        WriteAssets(
            [("Altinn.App.Core", "[9.0.0, )"), ("Altinn.Codelists", "[2.0.0, )")],
            ("Altinn.App.Core/9.0.0", """{ "Altinn.Platform.Models": "1.6.1" }"""),
            ("Altinn.Codelists/2.0.0", """{ "Altinn.App.Core": "8.0.0", "Microsoft.Extensions.Http": "8.0.0" }"""),
            ("Altinn.App.Clients.Fiks/8.1.0", """{ "Altinn.App.Core": "8.1.0" }"""),
            ("Altinn.FileAnalyzers/2.0.0", """{ "Altinn.App.Core": "[9.0.0, )" }""")
        );

        var (result, readRestore) = V8PackageCheck.Check(ProjectFile, readRestoreResult: true);

        Assert.Equal(
            [
                "Altinn.App.Clients.Fiks 8.1.0 is a v8 package, and the app gets it through another package. Find "
                    + "the package that brings it in, and update or remove it.",
                "Altinn.Codelists 2.0.0 is built for v8: it depends on Altinn.App.Core 8.0.0. Restore gives it "
                    + "the app's Altinn.App.Core, but the package was compiled against v8, so it can fail to build or "
                    + "to run. Update it to a version built for v9, or remove it.",
            ],
            result.Todos
        );
        Assert.True(readRestore);
    }

    [Fact]
    public void ReadsARestoreThatLeftOutAnInactiveReference()
    {
        _app.Write(
            "App.csproj",
            """
            <Project Sdk="Microsoft.NET.Sdk.Web">
              <ItemGroup>
                <PackageReference Include="Altinn.App.Core" Version="9.0.0" />
                <PackageReference Include="Altinn.Codelists" Version="2.0.0" />
              </ItemGroup>
              <ItemGroup Condition="'$(Configuration)' == 'Release'">
                <PackageReference Include="ReleaseOnly.Package" Version="1.0.0" />
              </ItemGroup>
            </Project>
            """
        );
        WriteAssets(
            [("Altinn.App.Core", "[9.0.0, )"), ("Altinn.Codelists", "[2.0.0, )")],
            ("Altinn.Codelists/2.0.0", """{ "Altinn.App.Core": "8.0.0" }""")
        );

        var (result, readRestore) = V8PackageCheck.Check(ProjectFile, readRestoreResult: true);

        Assert.True(readRestore);
        Assert.StartsWith(
            "Altinn.Codelists 2.0.0 is built for v8",
            Assert.Single(result.Todos),
            StringComparison.Ordinal
        );
    }

    [Fact]
    public void ReadsARestoreThatLeftOutAReferenceInAChoose()
    {
        _app.Write(
            "App.csproj",
            """
            <Project Sdk="Microsoft.NET.Sdk.Web">
              <ItemGroup>
                <PackageReference Include="Altinn.App.Core" Version="9.0.0" />
                <PackageReference Include="Altinn.Codelists" Version="2.0.0" />
              </ItemGroup>
              <Choose>
                <When Condition="'$(Configuration)' == 'Debug'">
                  <ItemGroup />
                </When>
                <Otherwise>
                  <ItemGroup>
                    <PackageReference Include="ReleaseOnly.Package" Version="1.0.0" />
                  </ItemGroup>
                </Otherwise>
              </Choose>
            </Project>
            """
        );
        WriteAssets(
            [("Altinn.App.Core", "[9.0.0, )"), ("Altinn.Codelists", "[2.0.0, )")],
            ("Altinn.Codelists/2.0.0", """{ "Altinn.App.Core": "8.0.0" }""")
        );

        var (result, readRestore) = V8PackageCheck.Check(ProjectFile, readRestoreResult: true);

        Assert.True(readRestore);
        Assert.StartsWith(
            "Altinn.Codelists 2.0.0 is built for v8",
            Assert.Single(result.Todos),
            StringComparison.Ordinal
        );
    }

    [Fact]
    public void ReadsARestoreOfOneOfAPackagesConditionalVersions()
    {
        _app.Write(
            "App.csproj",
            """
            <Project Sdk="Microsoft.NET.Sdk.Web">
              <ItemGroup>
                <PackageReference Include="Altinn.App.Core" Version="9.0.0" Condition="'$(Configuration)' == 'Debug'" />
                <PackageReference Include="Altinn.Codelists" Version="2.0.0" />
              </ItemGroup>
              <ItemGroup Condition="'$(Configuration)' == 'Release'">
                <PackageReference Include="Altinn.App.Core" Version="9.0.1" />
              </ItemGroup>
            </Project>
            """
        );
        WriteAssets(
            [("Altinn.App.Core", "[9.0.0, )"), ("Altinn.Codelists", "[2.0.0, )")],
            ("Altinn.Codelists/2.0.0", """{ "Altinn.App.Core": "8.0.0" }""")
        );

        var (result, readRestore) = V8PackageCheck.Check(ProjectFile, readRestoreResult: true);

        Assert.True(readRestore);
        Assert.StartsWith(
            "Altinn.Codelists 2.0.0 is built for v8",
            Assert.Single(result.Todos),
            StringComparison.Ordinal
        );
    }

    [Fact]
    public void ReadsARestoreOfAnExactPin()
    {
        WriteProject(("Altinn.App.Core", "[9.0.0]"), ("Altinn.Codelists", "2.0.0"));
        WriteAssets(
            [("Altinn.App.Core", "[9.0.0, 9.0.0]"), ("Altinn.Codelists", "[2.0.0, )")],
            ("Altinn.Codelists/2.0.0", """{ "Altinn.App.Core": "8.0.0" }""")
        );

        var (_, readRestore) = V8PackageCheck.Check(ProjectFile, readRestoreResult: true);

        Assert.True(readRestore);
    }

    [Fact]
    public void ReadsARestoreOfAReferenceThatListsPackages()
    {
        WriteProject(("Altinn.App.Core", "9.0.0"), ("Altinn.Codelists;Altinn.Other", "2.0.0"));
        WriteAssets(
            [("Altinn.App.Core", "[9.0.0, )"), ("Altinn.Codelists", "[2.0.0, )"), ("Altinn.Other", "[2.0.0, )")],
            ("Altinn.Codelists/2.0.0", """{ "Altinn.App.Core": "8.0.0" }""")
        );

        var (_, readRestore) = V8PackageCheck.Check(ProjectFile, readRestoreResult: true);

        Assert.True(readRestore);
    }

    [Fact]
    public void LeavesOutARestoreFromBeforeAPackageWasAdded()
    {
        WriteProject(("Altinn.App.Core", "9.0.0"), ("Altinn.Codelists", "2.0.0"));
        WriteAssets([("Altinn.App.Core", "[9.0.0, )")]);

        var (_, readRestore) = V8PackageCheck.Check(ProjectFile, readRestoreResult: true);

        Assert.False(readRestore);
    }

    [Fact]
    public void LeavesOutAFailedRestore()
    {
        WriteProject(("Altinn.App.Core", "9.0.0"), ("Altinn.Codelists", "2.0.0"));
        WriteAssets(
            [("Altinn.App.Core", "[9.0.0, )"), ("Altinn.Codelists", "[2.0.0, )")],
            ("Altinn.Codelists/2.0.0", """{ "Altinn.App.Core": "8.0.0" }""")
        );
        var assets = Path.Combine(_app.Root, "App", "obj", "project.assets.json");
        File.WriteAllText(
            assets,
            File.ReadAllText(assets)
                .Replace(
                    "\"version\": 3,",
                    "\"version\": 3, \"logs\": [{ \"code\": \"NU1101\", \"level\": \"Error\" }],",
                    StringComparison.Ordinal
                )
        );

        var (_, readRestore) = V8PackageCheck.Check(ProjectFile, readRestoreResult: true);

        Assert.False(readRestore);
    }

    [Fact]
    public void LeavesOutARestoreFromBeforeTheUpgrade()
    {
        WriteProject(("Altinn.App.Core", "9.0.0"), ("Altinn.Codelists", "2.0.0"));
        WriteAssets(
            [("Altinn.App.Core", "[8.5.0, )"), ("Altinn.Codelists", "[2.0.0, )")],
            ("Altinn.Codelists/2.0.0", """{ "Altinn.App.Core": "8.0.0" }""")
        );

        var (result, readRestore) = V8PackageCheck.Check(ProjectFile, readRestoreResult: true);

        Assert.Empty(result.Messages);
        Assert.False(readRestore);
    }

    [Fact]
    public void ReadsTheRestoreOnlyWhenTheBuildCheckRan()
    {
        WriteProject(("Altinn.App.Core", "9.0.0"), ("Altinn.Codelists", "2.0.0"));
        WriteAssets(
            [("Altinn.App.Core", "[9.0.0, )"), ("Altinn.Codelists", "[2.0.0, )")],
            ("Altinn.Codelists/2.0.0", """{ "Altinn.App.Core": "8.0.0" }""")
        );

        var (result, readRestore) = V8PackageCheck.Check(ProjectFile, readRestoreResult: false);

        Assert.Empty(result.Messages);
        Assert.False(readRestore);
    }
}
