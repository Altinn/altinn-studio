using System;
using Altinn.Studio.Common.Domain;
using Altinn.Studio.Common.Domain.App;
using Xunit;

namespace Altinn.Studio.Common.Tests.Domain.App;

// Altinn.Studio.Common has an Assert of its own, which the enclosing namespace would find first.
using Assert = Xunit.Assert;

public sealed class ReleaseDecisionTests
{
    private const string SpecHeader = "apiVersion: altinn.studio/v1\nkind: App\n";

    [Fact]
    public void Accept_GivesAV9AppTheDefaultSpecWithoutTheFile()
    {
        var release = Assert.IsType<AcceptedRelease.OnRuntimeVersion>(
            Accepted(Files(("App/App.csproj", Project("9.0.0"))))
        );

        Assert.Equal(9, release.RuntimeVersion.Number);
        Assert.Equal("9.0.0", release.LibraryVersion?.Value);
        Assert.Equal(AppSpec.Default, release.Spec);
    }

    [Fact]
    public void Accept_GivesAV9AppTheSpecItsFileSets()
    {
        var release = Assert.IsType<AcceptedRelease.OnRuntimeVersion>(
            Accepted(
                Files(
                    ("App/App.csproj", Project("9.0.0")),
                    ("deployment/app.yaml", SpecHeader + "spec:\n  scaling:\n    horizontal:\n      single: {}\n")
                )
            )
        );

        Assert.Equal(
            """{"apiVersion":"altinn.studio/v1","kind":"App","spec":{"scaling":{"horizontal":{"single":{}}}}}""",
            release.Spec.Record()
        );
    }

    [Theory]
    [InlineData("8.11.0")]
    [InlineData("9.0.0-preview.17")]
    public void Accept_GivesAnAppFromBeforeRuntimeVersionsAReleaseWithoutRuntimeVersion(string library)
    {
        var release = Assert.IsType<AcceptedRelease.WithoutRuntimeVersion>(
            Accepted(Files(("App/App.csproj", Project(library)), Dockerfile))
        );

        Assert.Equal(library, release.LibraryVersion?.Value);
    }

    [Fact]
    public void Accept_GivesNoLibraryVersionForAFloatingReference()
    {
        Assert.Null(Accepted(Files(("App/App.csproj", Project("8.*")), Dockerfile)).LibraryVersion);
    }

    [Fact]
    public void Accept_RefusesAnInvalidFileBeforeTheRuntimeVersion()
    {
        ReleaseDecision decision = Files(
                ("App/App.csproj", Project("10.0.0")),
                ("deployment/app.yaml", SpecHeader + "spec:\n  x: 1\n")
            )
            .AcceptRelease(TestContract.Value, TestContract.Owner);

        var refused = Assert.IsType<ReleaseDecision.RefusedSpec>(decision);
        Assert.Equal("/spec/x", Assert.Single(refused.Problems).Path);
    }

    [Fact]
    public void Accept_RefusesAFileThatIsNotUtf8()
    {
        var reader = new AppDescriptionReader();
        reader.Read(AppPath.Parse(AppSpec.FilePath), new ReadOnlyMemory<byte>([0x61, 0xff, 0x0a]));

        var refused = Assert.IsType<ReleaseDecision.RefusedSpec>(
            reader.Build().AcceptRelease(TestContract.Value, TestContract.Owner)
        );
        Assert.IsType<AppSpecProblem.NotUtf8>(Assert.Single(refused.Problems));
    }

    // Each app of the owner answers under its own path under /ttd/, and the app answers under its own without a route.
    // The spec's paths come first, then each environment's.
    [Fact]
    public void Accept_RefusesARoutePathUnderThePathOfTheOwnersApps()
    {
        AppDescription app = Files(
            ("App/App.csproj", Project("9.0.0")),
            (
                "deployment/app.yaml",
                SpecHeader
                    + "spec:\n  routes:\n    paths: [/ttdx/, /ttd/, /ttd/other-app/]\n"
                    + "  environments:\n    tt02:\n      routes:\n        paths: [/ttd/example-app/api/]\n"
            )
        );

        var refused = Assert.IsType<ReleaseDecision.RefusedRoutePaths>(
            app.AcceptRelease(TestContract.Value, TestContract.Owner)
        );

        Assert.Equal("/ttd/", refused.AppsPath);
        Assert.Equal(
            [
                new RoutePathOfApps("/spec/routes/paths/1", "/ttd/"),
                new RoutePathOfApps("/spec/routes/paths/2", "/ttd/other-app/"),
                new RoutePathOfApps("/spec/environments/tt02/routes/paths/0", "/ttd/example-app/api/"),
            ],
            refused.Paths
        );
    }

    // The file reads the same for every app, so the same paths are another owner's to take, and an owner that is not a
    // service owner has no host where its apps answer under /<org>/.
    [Fact]
    public void Accept_TakesARoutePathUnderThePathOfAnotherOwnersApps()
    {
        AppDescription app = Files(
            ("App/App.csproj", Project("9.0.0")),
            ("deployment/app.yaml", SpecHeader + "spec:\n  routes:\n    paths: [/ttd/api/]\n")
        );

        Assert.IsType<ReleaseDecision.Accepted>(app.AcceptRelease(TestContract.Value, ServiceOwnerCode.Parse("skd")));
        Assert.IsType<ReleaseDecision.Accepted>(app.AcceptRelease(TestContract.Value, owner: null));
    }

    // A route under the owner's apps is in the file, so it refuses the release before the runtime version.
    [Fact]
    public void Accept_RefusesARoutePathOfTheOwnersAppsBeforeTheRuntimeVersion()
    {
        AppDescription app = Files(
            ("App/App.csproj", Project("10.0.0")),
            ("deployment/app.yaml", SpecHeader + "spec:\n  routes:\n    paths: [/ttd/api/]\n")
        );

        Assert.IsType<ReleaseDecision.RefusedRoutePaths>(app.AcceptRelease(TestContract.Value, TestContract.Owner));
    }

    [Fact]
    public void Accept_RefusesAReleaseWhoseRuntimeVersionIsUnclear()
    {
        ReleaseDecision decision = Files(
                ("App/App.csproj", Project("9.0.0")),
                ("deployment/app.yaml", SpecHeader + "spec:\n  runtimeVersion: 9\n")
            )
            .AcceptRelease(TestContract.Value, TestContract.Owner);

        Assert.IsType<RuntimeVersionRefusal.SetByFormsApp>(
            Assert.IsType<ReleaseDecision.RefusedRuntimeVersion>(decision).Refusal
        );
    }

    [Theory]
    [InlineData("Dockerfile")]
    [InlineData("App/Dockerfile")]
    public void Accept_BuildsAnAppWithItsOwnDockerfile(string dockerfile)
    {
        var release = Assert.IsType<AcceptedRelease.OnRuntimeVersion>(
            Accepted(Files(("App/App.csproj", Project("9.0.0")), (dockerfile, "FROM scratch")))
        );

        Assert.Equal(dockerfile, Assert.IsType<ReleaseDockerfile.Own>(release.Dockerfile).Path.Value);
    }

    [Fact]
    public void Accept_BuildsWithTheDockerfileAtTheRootBeforeTheOneInApp()
    {
        var release = Assert.IsType<AcceptedRelease.OnRuntimeVersion>(
            Accepted(Files(("App/App.csproj", Project("9.0.0")), ("App/Dockerfile", "FROM scratch"), Dockerfile))
        );

        Assert.Equal("Dockerfile", Assert.IsType<ReleaseDockerfile.Own>(release.Dockerfile).Path.Value);
    }

    [Theory]
    [InlineData("<TargetFramework>net11.0</TargetFramework>", "9-11.0")]
    [InlineData("<V>11.0</V><TargetFramework>net$(V)</TargetFramework>", "9-11.0")]
    [InlineData(
        "<TargetFrameworks>net10.0;net11.0</TargetFrameworks><TargetFramework>net11.0</TargetFramework>",
        "9-11.0"
    )]
    [InlineData("<TargetFramework>NET12.1</TargetFramework>", "9-12.1")]
    public void Accept_BuildsAnAppWithoutADockerfileWithTheDefaultOfItsLine(string properties, string line)
    {
        var release = Assert.IsType<AcceptedRelease.OnRuntimeVersion>(
            Accepted(Files(("App/App.csproj", Project("9.0.0", properties))))
        );

        Assert.Equal(line, Assert.IsType<ReleaseDockerfile.FormsAppDefault>(release.Dockerfile).Line.Name);
    }

    // An app on the packages that the label publishes from a pull request, as the template has its project, gets the
    // runtime version and the line from them.
    [Fact]
    public void Accept_BuildsAnAppOnExperimentalPackagesWithoutADockerfileWithTheDefaultOfItsLine()
    {
        const string version = "9.0.0-preview.18.pr.22380.gecc5881f";
        var release = Assert.IsType<AcceptedRelease.OnRuntimeVersion>(
            Accepted(
                Files(
                    (
                        "App/App.csproj",
                        "<Project><PropertyGroup><TargetFramework>net11.0</TargetFramework>"
                            + "<AssemblyName>Altinn.Application</AssemblyName></PropertyGroup><ItemGroup>"
                            + $"<PackageReference Include=\"Altinn.App.Api.Experimental\" Version=\"{version}\" />"
                            + $"<PackageReference Include=\"Altinn.App.Core.Experimental\" Version=\"{version}\" />"
                            + "</ItemGroup></Project>"
                    )
                )
            )
        );

        Assert.Equal(9, release.RuntimeVersion.Number);
        Assert.Equal(version, release.LibraryVersion?.Value);
        Assert.Equal("9-11.0", Assert.IsType<ReleaseDockerfile.FormsAppDefault>(release.Dockerfile).Line.Name);
    }

    // The default copies the repository, so the build reads the same Directory.Build.props.
    [Fact]
    public void Accept_ReadsTheTargetFrameworkFromDirectoryBuildProps()
    {
        var release = Assert.IsType<AcceptedRelease.OnRuntimeVersion>(
            Accepted(
                Files(
                    ("App/App.csproj", Project("9.1.0", properties: "")),
                    (
                        "Directory.Build.props",
                        "<Project><PropertyGroup><TargetFramework>net11.0</TargetFramework></PropertyGroup></Project>"
                    )
                )
            )
        );

        var line = Assert.IsType<ReleaseDockerfile.FormsAppDefault>(release.Dockerfile).Line;
        Assert.Equal("9-11.0", line.Name);
        Assert.Equal("ghcr.io/altinn/altinn-studio/forms-app-dotnet-build:9-11.0", line.BuildImage);
        Assert.Equal("ghcr.io/altinn/altinn-studio/forms-app-dotnet:9-11.0", line.RuntimeImage);
    }

    [Theory]
    [InlineData("")]
    [InlineData("<TargetFramework>$(Missing)</TargetFramework>")]
    [InlineData("<TargetFrameworks>net10.0;net11.0</TargetFrameworks>")]
    [InlineData("<TargetFrameworks>net11.0</TargetFrameworks>")]
    [InlineData("<TargetFramework>net11.0-windows</TargetFramework>")]
    [InlineData("<TargetFramework>netstandard2.0</TargetFramework>")]
    public void Accept_RefusesAFormsAppWithoutADockerfileWhoseProjectBuildsForNoOneDotnet(string properties)
    {
        Assert.IsType<DockerfileRefusal.NoBaseImageLine>(
            Refused(Files(("App/App.csproj", Project("9.0.0", properties))))
        );
    }

    [Fact]
    public void Accept_RefusesAFormsAppWithoutADockerfileThatIsNotBuiltFromTheTemplatesProject()
    {
        Assert.IsType<DockerfileRefusal.NoBaseImageLine>(Refused(Files(("App/Application.csproj", Project("9.0.0")))));
    }

    // Studio's default starts Altinn.Application, so a project that builds another assembly would build an image that
    // does not start. MSBuild names the assembly after the project when AssemblyName is not set.
    [Theory]
    [InlineData(null, "App")]
    [InlineData("Altinn.App", "Altinn.App")]
    [InlineData("altinn.application", "altinn.application")]
    public void Accept_RefusesAFormsAppWithoutADockerfileWhoseProjectBuildsAnotherAssembly(
        string? assemblyName,
        string built
    )
    {
        var refusal = Assert.IsType<DockerfileRefusal.OtherAssemblyName>(
            Refused(Files(("App/App.csproj", Project("9.0.0", assemblyName: assemblyName))))
        );

        Assert.Equal(built, refusal.Name);
    }

    [Fact]
    public void Accept_BuildsAFormsAppThatBuildsAnotherAssemblyWithItsOwnDockerfile()
    {
        var release = Assert.IsType<AcceptedRelease.OnRuntimeVersion>(
            Accepted(Files(("App/App.csproj", Project("9.0.0", assemblyName: null)), ("Dockerfile", "FROM scratch")))
        );

        Assert.IsType<ReleaseDockerfile.Own>(release.Dockerfile);
    }

    // An app of another kind on a runtime version is built with its own Dockerfile, as forms apps are.
    [Theory]
    [InlineData("Dockerfile")]
    [InlineData("App/Dockerfile")]
    public void Accept_BuildsAnAppOfAnotherKindWithItsOwnDockerfile(string dockerfile)
    {
        var release = Assert.IsType<AcceptedRelease.OnRuntimeVersion>(
            Accepted(
                Files(
                    ("deployment/app.yaml", SpecHeader + "spec:\n  runtimeVersion: 9\n"),
                    (dockerfile, "FROM scratch")
                )
            )
        );

        Assert.Equal(dockerfile, Assert.IsType<ReleaseDockerfile.Own>(release.Dockerfile).Path.Value);
    }

    [Fact]
    public void Accept_RefusesAnAppOfAnotherKindWithoutADockerfile()
    {
        Assert.IsType<DockerfileRefusal.OtherKindOfApp>(
            Refused(
                Files(
                    (
                        "App/App.csproj",
                        "<Project><PropertyGroup><TargetFramework>net11.0</TargetFramework></PropertyGroup></Project>"
                    ),
                    ("deployment/app.yaml", SpecHeader + "spec:\n  runtimeVersion: 9\n")
                )
            )
        );
    }

    [Fact]
    public void Accept_RefusesAnAppWithoutADockerfileOrARuntimeVersion()
    {
        Assert.IsType<DockerfileRefusal.NotOnRuntimeVersion>(Refused(Files(("App/App.csproj", Project("8.11.0")))));
    }

    [Theory]
    [InlineData("deployment/app.yaml", true)]
    [InlineData("App/App.csproj", true)]
    [InlineData("deployment/App.yaml", false)]
    [InlineData("App/deployment/app.yaml", false)]
    [InlineData("App/models/model.cs", false)]
    [InlineData("Dockerfile", true)]
    [InlineData("App/Dockerfile", true)]
    [InlineData("dockerfile", false)]
    [InlineData("App/Dockerfile.dev", false)]
    public void Reader_NeedsWhatAcceptingReads(string path, bool needed)
    {
        Assert.Equal(needed, new AppDescriptionReader().Needs(AppPath.Parse(path)));
    }

    private static AcceptedRelease Accepted(AppDescription app) =>
        Assert.IsType<ReleaseDecision.Accepted>(app.AcceptRelease(TestContract.Value, TestContract.Owner)).Release;

    private static DockerfileRefusal Refused(AppDescription app) =>
        Assert
            .IsType<ReleaseDecision.RefusedDockerfile>(app.AcceptRelease(TestContract.Value, TestContract.Owner))
            .Refusal;

    private static AppDescription Files(params (string Path, string Content)[] files) => TestAppSource.Describe(files);

    private static (string Path, string Content) Dockerfile => ("Dockerfile", "FROM scratch");

    // A project as the template has it, which builds Altinn.Application unless assemblyName says otherwise.
    private static string Project(
        string version,
        string properties = "<TargetFramework>net11.0</TargetFramework>",
        string? assemblyName = "Altinn.Application"
    ) =>
        $"<Project><PropertyGroup>{properties}"
        + (assemblyName is null ? "" : $"<AssemblyName>{assemblyName}</AssemblyName>")
        + "</PropertyGroup>"
        + $"<ItemGroup><PackageReference Include=\"Altinn.App.Api\" Version=\"{version}\" /></ItemGroup></Project>";
}
