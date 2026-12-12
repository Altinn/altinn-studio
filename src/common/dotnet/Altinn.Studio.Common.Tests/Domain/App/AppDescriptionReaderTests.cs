using System;
using System.Globalization;
using System.Linq;
using System.Text;
using Altinn.Studio.Common.Domain;
using Altinn.Studio.Common.Domain.App;
using Xunit;

namespace Altinn.Studio.Common.Tests.Domain.App;

// Altinn.Studio.Common has an Assert of its own, which the enclosing namespace would find first.
using Assert = Xunit.Assert;

public sealed class AppDescriptionReaderTests
{
    private const string AppProject = """
        <Project Sdk="Microsoft.NET.Sdk.Web">
          <PropertyGroup>
            <TargetFramework>net8.0</TargetFramework>
          </PropertyGroup>
          <ItemGroup>
            <PackageReference Include="Altinn.App.Core" Version="8.1.0" />
            <PackageReference Include="Altinn.App.Api" Version="8.1.0">
              <CopyToOutputDirectory>lib\$(TargetFramework)\*.xml</CopyToOutputDirectory>
            </PackageReference>
            <PackageReference Include="Microsoft.VisualStudio.Azure.Containers.Tools.Targets" Version="1.19.6" />
          </ItemGroup>
        </Project>
        """;

    [Fact]
    public void Build_DescribesATypicalV8App()
    {
        var reader = new AppDescriptionReader();
        Read(reader, "App/App.csproj", AppProject);
        Read(reader, "App/views/Home/Index.cshtml", Index("4"));
        Read(reader, "App/ui/form/Settings.json", "{}");

        var description = Assert.IsType<AppDescription.FormsApp.V8>(reader.Build());

        ProjectDescription.WellFormed project = WellFormed(Assert.Single(description.Projects));
        Assert.Same(project, description.AppProject);
        Assert.Equal("App/App.csproj", project.Path.Value);
        Assert.Equal(["net8.0"], project.TargetFrameworks);
        Assert.Equal("net8.0", description.TargetFramework);
        Assert.Equal(
            [
                new PackageReference("Altinn.App.Core", "8.1.0"),
                new PackageReference("Altinn.App.Api", "8.1.0"),
                new PackageReference("Microsoft.VisualStudio.Azure.Containers.Tools.Targets", "1.19.6"),
            ],
            project.PackageReferences
        );
        Assert.Equal(("Altinn.App.Api", "8.1.0", 8), Package(description));
        Assert.Equal("4", description.FrontendVersion?.Value);
    }

    [Fact]
    public void Build_RetainsTheDeclarationAlongsideTheVersionItCanResolve()
    {
        var app = TestAppSource.Describe(
            (
                "Directory.Build.props",
                """
                <Project>
                  <PropertyGroup><LibVersion>8.11.3</LibVersion></PropertyGroup>
                  <ItemGroup Condition="'$(Local)' == 'true'"><ProjectReference Include="../Library.csproj" /></ItemGroup>
                </Project>
                """
            ),
            (
                AppPaths.Project,
                """
                <Project><ItemGroup>
                  <PackageReference Include="altinn.app.api" Version="$(LibVersion)" />
                  <PackageReference Include="Altinn.App.Core"><Version>8.11.3</Version></PackageReference>
                </ItemGroup></Project>
                """
            )
        );

        var project = WellFormed(Assert.Single(app.Projects));
        Assert.Equal("8.11.3", project.PackageReferences[0].Version);
        var api = project.Declarations.Packages[0];
        Assert.Equal("altinn.app.api", api.Name);
        Assert.Equal(FormsAppLibrary.ApiPackageName, FormsAppLibrary.FindName(api.Name));
        Assert.Equal("$(LibVersion)", api.Version);
        Assert.True(api.VersionAttribute);
        Assert.Equal("8.11.3", project.Declarations.Packages[1].Version);
        Assert.False(project.Declarations.Packages[1].VersionAttribute);
        Assert.Empty(project.ProjectReferences);
        Assert.Empty(project.Declarations.Projects);
        var props = Assert.IsType<ProjectReferenceItems>(project.BuildPropsReferences);
        Assert.True(Assert.Single(props.Projects).Conditional);
    }

    [Fact]
    public void Build_DescribesATypicalV9AppWithItsUiFolders()
    {
        var reader = new AppDescriptionReader();
        Read(reader, "App/App.csproj", Project("Altinn.App.Api", "9.0.0"));
        Read(reader, "App/ui/Task_2/Settings.json", "{}");
        Read(reader, "App/ui/Task_1/Settings.json", "{}");
        Assert.False(reader.Needs(TestAppSource.Path("App/ui/Task_1/layouts/Side1.json")));
        Assert.False(reader.Needs(TestAppSource.Path("App/ui/Settings.json")));
        Assert.False(reader.Needs(TestAppSource.Path("App/ui/a/b/Settings.json")));

        var description = Assert.IsType<AppDescription.FormsApp.V9>(reader.Build());

        Assert.Equal(("Altinn.App.Api", "9.0.0", 9), Package(description.Library));
        Assert.Equal(["Task_1", "Task_2"], description.Details.UiFolders);
    }

    [Theory]
    [InlineData("[8.0.0]", "[8.0.0]", 8)]
    [InlineData(" [ 7.4.1 ] ", "[ 7.4.1 ]", 7)]
    [InlineData("[8.0.0,9.0.0-0)", "[8.0.0,9.0.0-0)", 8)]
    [InlineData("08.11.1", "08.11.1", 8)]
    [InlineData("8.*", "8.*", 8)]
    [InlineData("9.0.0-preview.10", "9.0.0-preview.10", 9)]
    [InlineData("10.0.0+meta", "10.0.0+meta", 10)]
    [InlineData("8", "8", 8)]
    public void Build_ReadsTheMajorOfPinnedAndFloatingVersions(string declared, string version, int major)
    {
        var reader = new AppDescriptionReader();
        Read(reader, "App/App.csproj", Project("Altinn.App.Api", declared));

        Assert.Equal(("Altinn.App.Api", version, major), Package(reader.Build()));
    }

    [Theory]
    [InlineData("6.2.0", 6)]
    [InlineData("10.0.0-preview.1", 10)]
    [InlineData("11.*", 11)]
    public void Build_PreservesTheNumberOfAnUnsupportedMajor(string version, int major)
    {
        var reader = new AppDescriptionReader();
        Read(reader, AppPaths.Project, Project("Altinn.App.Api", version));
        Read(reader, "App/ui/Task_1/Settings.json", "{}");

        var app = Assert.IsType<AppDescription.FormsApp.OtherVersion>(reader.Build());

        Assert.Equal(major, app.Library.Major);
        Assert.Equal(version, app.LibraryReference.Version);
    }

    [Theory]
    [InlineData("[8,10)", 8, null)]
    [InlineData("[8,9]", 8, null)]
    [InlineData("[8,9)", 8, 8)]
    [InlineData("[9,10)", 9, 9)]
    [InlineData("[8,9.0.0-preview.2)", 8, null)]
    [InlineData("[9,)", 9, null)]
    [InlineData("(,9)", null, null)]
    [InlineData("*", 0, null)]
    public void Build_DistinguishesAnIntervalFromAKnownMajor(string version, int? lowest, int? target)
    {
        var reader = new AppDescriptionReader();
        Read(reader, AppPaths.Project, Project("Altinn.App.Api", version));

        var app = Assert.IsType<AppDescription.FormsApp.AmbiguousVersion>(reader.Build());

        Assert.Null(app.Library.Major);
        Assert.Null(app.Library.SemanticVersion);
        Assert.Equal(lowest, app.Library.LowestMajor);
        Assert.Equal(target, app.Library.TargetMajor);
        Assert.Equal(version, app.LibraryReference.Version);
    }

    [Theory]
    [InlineData("7.*", typeof(AppDescription.FormsApp.V7))]
    [InlineData("[8,8.11.0]", typeof(AppDescription.FormsApp.V8))]
    [InlineData("8.*", typeof(AppDescription.FormsApp.V8))]
    [InlineData("[8,9.0.0-0)", typeof(AppDescription.FormsApp.V8))]
    [InlineData("9.0.0-preview.*", typeof(AppDescription.FormsApp.V9))]
    public void Build_CanKnowTheMajorWithoutAnExactVersion(string version, Type type)
    {
        AppDescription app = TestAppSource.Describe((AppPaths.Project, Project("Altinn.App.Api", version)));

        Assert.IsType(type, app);
        var description = Assert.IsAssignableFrom<AppDescription.FormsApp.WithLibrary>(app);
        Assert.Null(description.Library.SemanticVersion);
        Assert.NotNull(description.Library.Major);
        Assert.Equal(description.Library.Major, description.Library.TargetMajor);
    }

    [Theory]
    [InlineData("9.0.0")]
    [InlineData("[8,10)")]
    [InlineData("$(Unknown)")]
    public void Build_OtherPackagesMustConfirmTheMajorBeforeSelectingRules(string core)
    {
        var app = TestAppSource.Describe(
            (
                AppPaths.Project,
                $"""
                <Project><ItemGroup>
                  <PackageReference Include="altinn.app.core" Version="{core}" />
                  <PackageReference Include="Altinn.App.Api" Version="8.1.0" />
                </ItemGroup></Project>
                """
            )
        );

        var mixed = Assert.IsType<AppDescription.FormsApp.MixedReferences>(app);

        Assert.Equal("Altinn.App.Api", mixed.Library.Name);
        Assert.Equal(8, mixed.Library.Major);
        Assert.Equal(2, WellFormed(mixed.AppProject!).PackageReferences.Count);
    }

    [Fact]
    public void Build_AllowsDifferentVersionsInTheSameMajor()
    {
        var app = TestAppSource.Describe(
            (
                AppPaths.Project,
                """
                <Project><ItemGroup>
                  <PackageReference Include="Altinn.App.Core" Version="8.2.0" />
                  <PackageReference Include="Altinn.App.Api" Version="8.1.0" />
                </ItemGroup></Project>
                """
            )
        );

        Assert.IsType<AppDescription.FormsApp.V8>(app);
    }

    [Theory]
    [InlineData("[8.*,9.0.0)")]
    [InlineData("[]")]
    [InlineData("latest")]
    [InlineData("v8.0.0")]
    [InlineData("8.5.0.1")]
    public void Build_DoesNotGuessTheGenerationOfAVersionItCannotRead(string declared)
    {
        var reader = new AppDescriptionReader();
        Read(reader, "App/App.csproj", Project("Altinn.App.Api", declared));

        var unknown = Assert.IsType<AppDescription.FormsApp.UnknownGeneration>(reader.Build());

        Assert.Equal(new PackageReference("Altinn.App.Api", declared.Trim()), unknown.LibraryReference);
        Assert.Null(unknown.FrontendVersion);
        Assert.Equal(UnknownGenerationReason.VersionNotReadable, unknown.Reason);
        Assert.Equal("App/App.csproj", unknown.AppProject?.Path.Value);
    }

    [Fact]
    public void Build_DoesNotGuessTheGenerationOfAVersionThatCannotBeResolved()
    {
        var reader = new AppDescriptionReader();
        Read(reader, "App/App.csproj", Project("Altinn.App.Api", "$(Unresolved)"));

        var unknown = Assert.IsType<AppDescription.FormsApp.UnknownGeneration>(reader.Build());

        Assert.Equal(new PackageReference("Altinn.App.Api", null), unknown.LibraryReference);
        Assert.Equal(UnknownGenerationReason.VersionNotResolved, unknown.Reason);
    }

    // The index page is the proof when no project references Altinn.App: an app frontend of version 4 or lower goes
    // with v8. Ten production apps get Altinn.App through a package of their own, and their page loads app frontend
    // 4.37.0.
    [Theory]
    [InlineData("4.37.0")]
    [InlineData("4")]
    [InlineData("3")]
    public void Build_DistinguishesALegacyFrontendFromAKnownLibrary(string frontend)
    {
        var reader = new AppDescriptionReader();
        Read(reader, "App/App.csproj", Project("Dibk.Ftpb.Common.AltinnApps", "1.7.5"));
        Read(reader, "App/views/Home/Index.cshtml", Index(frontend));

        var description = Assert.IsType<AppDescription.FormsApp.LegacyFrontend>(reader.Build());

        Assert.Null(description.LibraryReference);
        Assert.Equal(frontend, description.FrontendVersion.Value);
    }

    // A reference that cannot be read may be to v9, and the page would then contradict it. So the page proves
    // nothing while a reference is there, also one of a project that the app's project does not reference.
    [Theory]
    [InlineData("App/App.csproj", "[8.*,9.0.0)", UnknownGenerationReason.VersionNotReadable)]
    [InlineData("App/App.csproj", "$(Unresolved)", UnknownGenerationReason.VersionNotResolved)]
    [InlineData("App.Tests/App.Tests.csproj", "8.0.0", UnknownGenerationReason.NotReferencedByAppProject)]
    // The type is internal as built for netstandard2.0, where a public method cannot name it.
    public void Build_DoesNotTakeThePageForProofWhenAProjectReferencesAltinnApp(
        string project,
        string version,
        object reason
    )
    {
        var reader = new AppDescriptionReader();
        Read(reader, "App/App.csproj", Project("Swashbuckle.AspNetCore", "10.1.7"));
        Read(reader, project, Project("Altinn.App.Api", version));
        Read(reader, "App/views/Home/Index.cshtml", Index("4"));

        var unknown = Assert.IsType<AppDescription.FormsApp.UnknownGeneration>(reader.Build());

        Assert.Equal(reason, unknown.Reason);
        Assert.Equal("4", unknown.FrontendVersion?.Value);
    }

    [Fact]
    public void Build_TakesThePackageBeforeThePage()
    {
        var reader = new AppDescriptionReader();
        Read(reader, "App/App.csproj", Project("Altinn.App.Api", "7.0.0"));
        Read(reader, "App/views/Home/Index.cshtml", Index("5"));

        var description = Assert.IsType<AppDescription.FormsApp.V7>(reader.Build());

        Assert.Equal(7, description.Library.Major);
        Assert.Equal("5", description.FrontendVersion?.Value);
    }

    // An upgrade to v9 that keeps a customized index page leaves an app like this, which is on neither contract.
    [Theory]
    [InlineData(
        "<script src=\"https://altinncdn.no/toolkits/altinn-app-frontend/4/altinn-app-frontend.js\"></script>",
        "4"
    )]
    [InlineData(
        "<script src=\"https://altinncdn.no/toolkits/altinn-app-frontend/3/altinn-app-frontend.js\"></script>",
        "3"
    )]
    [InlineData("<meta data-altinn-app-frontend-version=\"4.5.0-local\" />", "4.5.0-local")]
    public void Build_SaysThatAPackageOfV9AndAnAppFrontendOfV8AreInconsistent(string page, string frontend)
    {
        var reader = new AppDescriptionReader();
        Read(reader, "App/App.csproj", Project("Altinn.App.Api", "9.0.0"));
        Read(reader, "App/views/Home/Index.cshtml", page);
        Read(reader, "App/ui/Task_1/Settings.json", "{}");

        var description = Assert.IsType<AppDescription.FormsApp.Inconsistent>(reader.Build());

        Assert.Equal(9, description.Library.Major);
        Assert.Equal(frontend, description.FrontendVersion?.Value);
        Assert.Equal(new PackageReference("Altinn.App.Api", "9.0.0"), description.LibraryReference);
    }

    // A page that names no version, or one later than those that go with v8, contradicts nothing.
    [Theory]
    [InlineData("<html><body>custom</body></html>")]
    [InlineData("<script src=\"https://altinncdn.no/toolkits/altinn-app-frontend/5/altinn-app-frontend.js\"></script>")]
    public void Build_KeepsAnAppOnV9ThatHasAPageWithoutAnAppFrontendOfV8(string page)
    {
        var reader = new AppDescriptionReader();
        Read(reader, "App/App.csproj", Project("Altinn.App.Api", "9.0.0"));
        Read(reader, "App/views/Home/Index.cshtml", page);

        Assert.IsType<AppDescription.FormsApp.V9>(reader.Build());
    }

    [Fact]
    public void Build_KnowsAFormsAppByItsPageAlsoWhenThePageProvesNoGeneration()
    {
        var reader = new AppDescriptionReader();
        Read(reader, "App/App.csproj", Project("Dibk.Ftpb.Common.AltinnApps", "1.7.5"));
        Read(reader, "App/views/Home/Index.cshtml", Index("5"));

        var unknown = Assert.IsType<AppDescription.FormsApp.UnknownGeneration>(reader.Build());

        Assert.Null(unknown.LibraryReference);
        Assert.Equal("5", unknown.FrontendVersion?.Value);
        Assert.Equal(UnknownGenerationReason.FrontendNotOfV8, unknown.Reason);
    }

    // Designer takes these for apps on v8, in AltinnAppGitRepository.GetSchemaUrl, ReleaseService and
    // AppVersionService. Here they are of no known kind, and a caller decides what to take them for.
    [Theory]
    [InlineData("")]
    [InlineData("<html><body>custom</body></html>")]
    public void Build_DoesNotRecognizeAnAppWithoutAFormsAppLibraryOrAnAppFrontend(string page)
    {
        var reader = new AppDescriptionReader();
        Read(reader, "App/App.csproj", Project("Swashbuckle.AspNetCore", "10.1.7"));
        Read(reader, "App/ui/form/Settings.json", "{}");
        if (page.Length > 0)
        {
            Read(reader, "App/views/Home/Index.cshtml", page);
        }

        var description = Assert.IsType<AppDescription.Unrecognized>(reader.Build());
        Assert.Equal("App/App.csproj", description.AppProject?.Path.Value);
    }

    [Fact]
    public void Build_ResolvesPropertiesFromTheProjectAndDirectoryBuildProps()
    {
        var reader = new AppDescriptionReader();
        Read(
            reader,
            "Directory.Build.props",
            "<Project><PropertyGroup><Patch>3</Patch><AltinnVersion>8.2.$(Patch)</AltinnVersion></PropertyGroup></Project>"
        );
        Read(
            reader,
            "App/App.csproj",
            """
            <Project>
              <PropertyGroup><Tfm>net8.0</Tfm><TargetFramework>$(Tfm)</TargetFramework></PropertyGroup>
              <ItemGroup>
                <PackageReference Include="Altinn.App.Api.Experimental"><Version>$(AltinnVersion)</Version></PackageReference>
                <PackageReference Include="Unknown" Version="$(NotSet)" />
                <PackageReference Include="Function" Version="$([System.String]::Copy('1.0.0'))" />
              </ItemGroup>
            </Project>
            """
        );

        AppDescription description = reader.Build();

        Assert.Equal(("Altinn.App.Api.Experimental", "8.2.3", 8), Package(description));
        Assert.Equal("net8.0", description.TargetFramework);
        Assert.Equal(
            [
                new PackageReference("Altinn.App.Api.Experimental", "8.2.3"),
                new PackageReference("Unknown", null),
                new PackageReference("Function", null),
            ],
            WellFormed(description.Projects[0]).PackageReferences
        );
    }

    [Fact]
    public void Build_UsesCentralPackageVersionsAndOverrides()
    {
        var reader = new AppDescriptionReader();
        Read(
            reader,
            "Directory.Packages.props",
            """
            <Project>
              <PropertyGroup><ManagePackageVersionsCentrally>true</ManagePackageVersionsCentrally></PropertyGroup>
              <ItemGroup>
                <PackageVersion Include="Altinn.App.Api" Version="8.5.0" />
                <PackageVersion Include="Newtonsoft.Json" Version="13.0.3" />
              </ItemGroup>
            </Project>
            """
        );
        Read(
            reader,
            "App/App.csproj",
            """
            <Project>
              <ItemGroup>
                <PackageReference Include="Altinn.App.Api" />
                <PackageReference Include="Newtonsoft.Json" VersionOverride="13.0.1" />
              </ItemGroup>
            </Project>
            """
        );

        AppDescription description = reader.Build();

        Assert.Equal(
            [new PackageReference("Altinn.App.Api", "8.5.0"), new PackageReference("Newtonsoft.Json", "13.0.1")],
            WellFormed(description.Projects[0]).PackageReferences
        );
    }

    // Central package management is off until a property turns it on, and NuGet then ignores the central versions.
    [Theory]
    [InlineData("")]
    [InlineData(
        "<PropertyGroup><ManagePackageVersionsCentrally>false</ManagePackageVersionsCentrally></PropertyGroup>"
    )]
    public void Build_IgnoresCentralVersionsWhenTheyAreNotTurnedOn(string properties)
    {
        var reader = new AppDescriptionReader();
        Read(
            reader,
            "Directory.Packages.props",
            "<Project><ItemGroup><PackageVersion Include=\"Altinn.App.Api\" Version=\"9.0.0\" /></ItemGroup></Project>"
        );
        Read(
            reader,
            "App/App.csproj",
            $"<Project>{properties}<ItemGroup><PackageReference Include=\"Altinn.App.Api\" VersionOverride=\"9.1.0\" /></ItemGroup></Project>"
        );

        var unknown = Assert.IsType<AppDescription.FormsApp.UnknownGeneration>(reader.Build());
        Assert.Null(unknown.LibraryReference?.Version);
    }

    // MSBuild sets properties in order, so a property has the values that others had where it was set. It reads the
    // items after every property, so an item has the values the properties have in the end.
    [Theory]
    [InlineData("<A>8.0.0</A><B>$(A)</B><A>9.0.0</A>", "$(B)", "8.0.0")]
    [InlineData("<A>8.0.0</A><B>$(A)</B><A>9.0.0</A>", "$(A)", "9.0.0")]
    [InlineData("<B>$(A)</B><A>8.0.0</A>", "$(B)", null)]
    [InlineData("<A>$(A)</A>", "$(A)", null)]
    [InlineData("<A>8</A><B>$(A).$(A)</B><A>$(B).0</A>", "$(A)", "8.8.0")]
    public void Build_ResolvesAPropertyWhereItIsSet(string properties, string declared, string? version)
    {
        var reader = new AppDescriptionReader();
        Read(
            reader,
            "App/App.csproj",
            $"<Project><ItemGroup><PackageReference Include=\"Altinn.App.Api\" Version=\"{declared}\" /></ItemGroup>"
                + $"<PropertyGroup>{properties}</PropertyGroup></Project>"
        );

        Assert.Equal(
            [new PackageReference("Altinn.App.Api", version)],
            WellFormed(reader.Build().Projects[0]).PackageReferences
        );
    }

    // The limit is on the whole value, with the text between the references to properties.
    [Theory]
    [InlineData(4086, true)]
    [InlineData(4087, false)]
    public void Build_CountsTheTextAroundAPropertyTowardTheLimitOnAValue(int textLength, bool known)
    {
        string text = new('8', textLength);
        var reader = new AppDescriptionReader();
        Read(
            reader,
            "App/App.csproj",
            $"<Project><PropertyGroup><V>0123456789</V><W>{text}$(V)</W></PropertyGroup>"
                + "<ItemGroup><PackageReference Include=\"Other\" Version=\"$(W)\" /></ItemGroup></Project>"
        );

        Assert.Equal(
            [new PackageReference("Other", known ? text + "0123456789" : null)],
            WellFormed(reader.Build().Projects[0]).PackageReferences
        );
    }

    [Fact]
    public void Build_GivesUpOnPropertiesThatGrowByRepeatingEachOther()
    {
        var properties = new StringBuilder("<P0>8</P0>");
        for (int i = 1; i <= 40; i++)
        {
            properties.Append(CultureInfo.InvariantCulture, $"<P{i}>$(P{i - 1})$(P{i - 1})</P{i}>");
        }

        var reader = new AppDescriptionReader();
        Read(
            reader,
            "App/App.csproj",
            $"<Project><PropertyGroup>{properties}</PropertyGroup>"
                + "<ItemGroup><PackageReference Include=\"Altinn.App.Api\" Version=\"$(P40)\" /></ItemGroup></Project>"
        );

        var unknown = Assert.IsType<AppDescription.FormsApp.UnknownGeneration>(reader.Build());
        Assert.Null(unknown.LibraryReference?.Version);
    }

    // What an Update, a Remove or a second Include leaves is for MSBuild and NuGet to say, so the version is unknown.
    [Theory]
    [InlineData("<PackageReference Update=\"altinn.app.api\" Version=\"9.0.0\" />", null)]
    [InlineData("<PackageReference Update=\"Other;Altinn.App.Api\"><Version>9.0.0</Version></PackageReference>", null)]
    [InlineData("<PackageReference Update=\"Altinn.App.Api\" PrivateAssets=\"all\" />", null)]
    [InlineData("<PackageReference Update=\"@(PackageReference)\" Version=\"9.0.0\" />", null)]
    [InlineData("<PackageReference Update=\"Altinn.*\" Version=\"9.0.0\" />", null)]
    [InlineData("<PackageReference Remove=\"Altinn.App.Api\" />", null)]
    [InlineData("<PackageReference Include=\"Altinn.App.Api\" Version=\"9.0.0\" />", null)]
    [InlineData("<PackageReference Include=\"Altinn.App.Api\" Version=\"8.0.0\" />", null)]
    [InlineData("<PackageReference Update=\"Other\" Version=\"9.0.0\" />", "8.0.0")]
    [InlineData("<PackageReference Include=\"Other\" Version=\"9.0.0\" />", "8.0.0")]
    public void Build_KnowsOnlyAVersionThatOneIncludeGives(string second, string? version)
    {
        var reader = new AppDescriptionReader();
        Read(
            reader,
            "Directory.Build.props",
            "<Project><ItemGroup><PackageReference Include=\"Altinn.App.Api\" Version=\"8.0.0\" /></ItemGroup></Project>"
        );
        Read(reader, "App/App.csproj", $"<Project><ItemGroup>{second}</ItemGroup></Project>");

        Assert.Equal(
            new PackageReference("Altinn.App.Api", version),
            WellFormed(reader.Build().Projects[0]).PackageReferences[0]
        );
    }

    // The same holds for a central version, which is then no answer for a reference without a version of its own.
    [Theory]
    [InlineData("<PackageVersion Update=\"Altinn.App.Api\" Version=\"9.0.0\" />")]
    [InlineData("<PackageVersion Include=\"Altinn.App.Api\" Version=\"9.0.0\" />")]
    [InlineData("<PackageVersion Remove=\"Altinn.App.Api\" />")]
    [InlineData("<PackageReference Update=\"Altinn.App.Api\" VersionOverride=\"9.0.0\" Condition=\"'1' == '1'\" />")]
    public void Build_KnowsOnlyACentralVersionThatOneIncludeGives(string second)
    {
        var reader = new AppDescriptionReader();
        Read(
            reader,
            "Directory.Packages.props",
            "<Project><PropertyGroup><ManagePackageVersionsCentrally>true</ManagePackageVersionsCentrally></PropertyGroup>"
                + "<ItemGroup><PackageVersion Include=\"Altinn.App.Api\" Version=\"8.0.0\" /></ItemGroup></Project>"
        );
        Read(
            reader,
            "App/App.csproj",
            $"<Project><ItemGroup><PackageReference Include=\"Altinn.App.Api\" />{second}</ItemGroup></Project>"
        );

        var unknown = Assert.IsType<AppDescription.FormsApp.UnknownGeneration>(reader.Build());
        Assert.Equal(new PackageReference("Altinn.App.Api", null), unknown.LibraryReference);
        Assert.Equal(UnknownGenerationReason.VersionNotResolved, unknown.Reason);
    }

    [Fact]
    public void Build_TakesAConditionOnTheVersionElementForUnknown()
    {
        var reader = new AppDescriptionReader();
        Read(
            reader,
            "App/App.csproj",
            "<Project><ItemGroup><PackageReference Include=\"Altinn.App.Api\" Version=\"8.0.0\">"
                + "<Version Condition=\"'1' == '2'\">9.0.0</Version></PackageReference></ItemGroup></Project>"
        );

        var unknown = Assert.IsType<AppDescription.FormsApp.UnknownGeneration>(reader.Build());
        Assert.Null(unknown.LibraryReference?.Version);
    }

    // Every project gets the items of the props files above it, so the work is the projects times those items. The
    // reader stops at a limit, after it has read the app's project.
    [Fact]
    public void Build_StopsReadingProjectsAtALimitOnTheWork()
    {
        var items = new StringBuilder();
        for (int i = 0; i < 20_000; i++)
        {
            items.Append(CultureInfo.InvariantCulture, $"<PackageReference Include=\"P{i}\" Version=\"1.0.0\" />");
        }

        var reader = new AppDescriptionReader();
        Read(reader, "Directory.Build.props", $"<Project><ItemGroup>{items}</ItemGroup></Project>");
        Read(reader, "App/App.csproj", Project("Altinn.App.Api", "8.0.0"));
        for (int i = 0; i < 2_000; i++)
        {
            Read(reader, string.Create(CultureInfo.InvariantCulture, $"Aaa{i}/P.csproj"), "<Project />");
        }

        var description = Assert.IsType<AppDescription.FormsApp.V8>(reader.Build());

        Assert.Equal(20_001, WellFormed(description.AppProject!).PackageReferences.Count);
        Assert.Equal(2_001, description.Projects.Count);
        Assert.InRange(description.Projects.Count(p => p is ProjectDescription.WellFormed), 2, 60);
        Assert.Equal(
            description.Projects.Count,
            description.Projects.Count(p => p is ProjectDescription.WellFormed or ProjectDescription.NotRead)
        );
    }

    // A project that alone takes more work than the limit is not read, and neither is its Altinn.App reference.
    [Theory]
    [InlineData("<PropertyGroup><A>{0}</A>{1}</PropertyGroup>", 4_000, "<P>$(A)</P>", 400)]
    [InlineData("<ItemGroup>{1}</ItemGroup>", 0, "<ProjectReference Include=\"..\\Other\\Other.csproj\" />", 60_000)]
    [InlineData("<ItemGroup><PackageReference Include=\"{1}\" /></ItemGroup>", 0, "P;", 600_000)]
    public void Build_DoesNotReadAProjectThatTakesMoreWorkThanTheLimit(
        string group,
        int text,
        string repeated,
        int count
    )
    {
        string body = string.Format(
            CultureInfo.InvariantCulture,
            group,
            new string('8', text),
            string.Concat(Enumerable.Repeat(repeated, count))
        );
        var reader = new AppDescriptionReader();
        Read(
            reader,
            "App/App.csproj",
            $"<Project>{body}<ItemGroup><PackageReference Include=\"Altinn.App.Api\" Version=\"8.0.0\" /></ItemGroup></Project>"
        );

        var description = Assert.IsType<AppDescription.Unrecognized>(reader.Build());
        Assert.IsType<ProjectDescription.NotRead>(description.AppProject);
    }

    // Whether a condition holds is not known without evaluating the project, so what it decides is not known either.
    [Theory]
    [InlineData(
        "<PropertyGroup><V>8.0.0</V><V Condition=\"'1' == '2'\">9.0.0</V></PropertyGroup>",
        "<PackageReference Include=\"Altinn.App.Api\" Version=\"$(V)\" />"
    )]
    [InlineData(
        "<PropertyGroup><V>8.0.0</V></PropertyGroup><PropertyGroup Condition=\"'1' == '2'\"><V>9.0.0</V></PropertyGroup>",
        "<PackageReference Include=\"Altinn.App.Api\" Version=\"$(V)\" />"
    )]
    [InlineData("", "<PackageReference Include=\"Altinn.App.Api\" Version=\"9.0.0\" Condition=\"'1' == '2'\" />")]
    [InlineData(
        "",
        "<PackageReference Include=\"Altinn.App.Api\" Version=\"8.0.0\" /></ItemGroup><ItemGroup Condition=\"'1' == '2'\">"
            + "<PackageReference Include=\"Altinn.App.Api\" Version=\"9.0.0\" />"
    )]
    public void Build_TakesWhatAConditionDecidesForUnknown(string properties, string items)
    {
        var reader = new AppDescriptionReader();
        Read(reader, "App/App.csproj", $"<Project>{properties}<ItemGroup>{items}</ItemGroup></Project>");

        var unknown = Assert.IsType<AppDescription.FormsApp.UnknownGeneration>(reader.Build());
        Assert.Null(unknown.LibraryReference?.Version);
    }

    // MSBuild imports the nearest Directory.Build.props and stops there, so one that is malformed hides the ones above.
    [Fact]
    public void Build_StopsAtTheNearestPropsAlsoWhenItIsMalformed()
    {
        var reader = new AppDescriptionReader();
        Read(reader, "Directory.Build.props", "<Project><PropertyGroup><V>9.0.0</V></PropertyGroup></Project>");
        Read(reader, "App/Directory.Build.props", "not xml");
        Read(
            reader,
            "App/App.csproj",
            "<Project><ItemGroup><PackageReference Include=\"Altinn.App.Api\" Version=\"$(V)\" /></ItemGroup></Project>"
        );

        var unknown = Assert.IsType<AppDescription.FormsApp.UnknownGeneration>(reader.Build());
        Assert.Null(unknown.LibraryReference?.Version);
    }

    [Fact]
    public void Build_TakesTheAltinnPackageOfTheAppProjectBeforeAnotherProjects()
    {
        var reader = new AppDescriptionReader();
        Read(
            reader,
            "App.IntegrationTests/App.IntegrationTests.csproj",
            "<Project><PropertyGroup><TargetFrameworks>net8.0;net9.0</TargetFrameworks></PropertyGroup>"
                + "<ItemGroup><PackageReference Include=\"Altinn.App.Api\" Version=\"7.0.0\" /></ItemGroup></Project>"
        );
        Read(reader, "App/App.csproj", Project("Altinn.App.Core", "8.0.0"));

        AppDescription description = reader.Build();

        Assert.Equal(
            ["App.IntegrationTests/App.IntegrationTests.csproj", "App/App.csproj"],
            description.Projects.Select(p => p.Path.Value)
        );
        Assert.Equal("App/App.csproj", description.AppProject?.Path.Value);
        Assert.Equal(("Altinn.App.Core", "8.0.0", 8), Package(description));
        Assert.Equal(["net8.0", "net9.0"], WellFormed(description.Projects[0]).TargetFrameworks);
        Assert.Null(description.TargetFramework);
    }

    // NuGet takes the highest version the nearest projects ask for, and which one that is depends on which versions
    // exist. A restore of these takes 9.0.0.
    [Fact]
    public void Build_DoesNotChooseBetweenNearestProjectsThatDisagree()
    {
        var reader = new AppDescriptionReader();
        Read(
            reader,
            "App/App.csproj",
            "<Project><ItemGroup><ProjectReference Include=\"..\\A\\A.csproj\" />"
                + "<ProjectReference Include=\"..\\B\\B.csproj\" /></ItemGroup></Project>"
        );
        Read(reader, "A/A.csproj", Project("Altinn.App.Api", "8.11.1"));
        Read(reader, "B/B.csproj", Project("Altinn.App.Api", "9.0.0"));

        var unknown = Assert.IsType<AppDescription.FormsApp.UnknownGeneration>(reader.Build());

        Assert.Equal(UnknownGenerationReason.ProjectsDisagree, unknown.Reason);
        Assert.Equal(new PackageReference("Altinn.App.Api", "8.11.1"), unknown.LibraryReference);
    }

    // A restore of these gives one 9.0.0, however each project writes it.
    [Theory]
    [InlineData("9.0", "[9.0.0]")]
    [InlineData("9.0.0-RC.1", "[9.0.0-rc.1]")]
    public void Build_TakesNearestProjectsThatAgreeOnTheVersionHoweverTheyWriteIt(string a, string b)
    {
        var reader = new AppDescriptionReader();
        Read(
            reader,
            "App/App.csproj",
            "<Project><ItemGroup><ProjectReference Include=\"..\\A\\A.csproj\" />"
                + "<ProjectReference Include=\"..\\B\\B.csproj\" /></ItemGroup></Project>"
        );
        Read(reader, "A/A.csproj", Project("Altinn.App.Api", a));
        Read(reader, "B/B.csproj", Project("Altinn.App.Api", b));

        Assert.Equal(("Altinn.App.Api", a, 9), Package(reader.Build()));
    }

    [Theory]
    [InlineData("2147483647.*")]
    [InlineData("9.2147483647.*")]
    [InlineData("9.0.2147483647.*")]
    public void Build_ReadsAVersionAtTheLargestNumberWithoutThrowing(string version)
    {
        var reader = new AppDescriptionReader();
        Read(reader, "App/App.csproj", Project("Altinn.App.Api", version));

        Assert.IsAssignableFrom<AppDescription.FormsApp>(reader.Build());
    }

    [Fact]
    public void Build_TakesTheAppProjectsOwnReferenceOverTheProjectsItReferences()
    {
        var reader = new AppDescriptionReader();
        Read(
            reader,
            "App/App.csproj",
            "<Project><ItemGroup><PackageReference Include=\"Altinn.App.Api\" Version=\"8.11.1\" />"
                + "<ProjectReference Include=\"..\\A\\A.csproj\" /><ProjectReference Include=\"..\\B\\B.csproj\" />"
                + "</ItemGroup></Project>"
        );
        Read(reader, "A/A.csproj", Project("Altinn.App.Api", "8.11.1"));
        Read(reader, "B/B.csproj", Project("Altinn.App.Api", "8.12.0"));

        Assert.Equal(("Altinn.App.Api", "8.11.1", 8), Package(reader.Build()));
    }

    // An imported file can set the property again, as a restore of this shows: it takes 9.0.0.
    [Theory]
    [InlineData("<Import Project=\"versions.props\" />")]
    [InlineData("<ImportGroup><Import Project=\"versions.props\" /></ImportGroup>")]
    public void Build_DoesNotResolveAVersionFromAPropertyWhenAFileIsImported(string import)
    {
        var reader = new AppDescriptionReader();
        Read(
            reader,
            "App/App.csproj",
            $"<Project><PropertyGroup><LibraryVersion>8.11.1</LibraryVersion></PropertyGroup>{import}"
                + "<ItemGroup><PackageReference Include=\"Altinn.App.Api\" Version=\"$(LibraryVersion)\" /></ItemGroup></Project>"
        );

        var unknown = Assert.IsType<AppDescription.FormsApp.UnknownGeneration>(reader.Build());

        Assert.Equal(UnknownGenerationReason.VersionNotResolved, unknown.Reason);
    }

    [Fact]
    public void Build_ResolvesAWrittenVersionAlsoWhenAFileIsImported()
    {
        var reader = new AppDescriptionReader();
        Read(
            reader,
            "App/App.csproj",
            "<Project><Import Project=\"versions.props\" />"
                + "<ItemGroup><PackageReference Include=\"Altinn.App.Api\" Version=\"8.11.1\" /></ItemGroup></Project>"
        );

        Assert.Equal(("Altinn.App.Api", "8.11.1", 8), Package(reader.Build()));
    }

    // MSBuild looks for Directory.Build.props by that name, and the build runs on Linux.
    [Fact]
    public void Build_ReadsADirectoryBuildPropsOnlyByItsExactName()
    {
        var reader = new AppDescriptionReader();
        Read(
            reader,
            "App/App.csproj",
            "<Project><PropertyGroup><TargetFramework>net8.0</TargetFramework></PropertyGroup></Project>"
        );
        Assert.False(reader.Needs(TestAppSource.Path("directory.build.props")));

        Assert.IsType<AppDescription.Unrecognized>(reader.Build());
    }

    [Fact]
    public void Build_TakesTheAltinnPackageOfAProjectTheAppProjectReferences()
    {
        var reader = new AppDescriptionReader();
        Read(
            reader,
            "App/App.csproj",
            "<Project><ItemGroup><ProjectReference Include=\"..\\Shared\\Shared.csproj\" />"
                + "<ProjectReference Include=\"..\\..\\outside\\Outside.csproj\" /></ItemGroup></Project>"
        );
        Read(
            reader,
            "Shared/Shared.csproj",
            "<Project><ItemGroup><ProjectReference Include=\"./../shared/core/Core.csproj;../App/App.csproj\" /></ItemGroup></Project>"
        );
        Read(reader, "Shared/Core/Core.csproj", Project("Altinn.App.Core", "8.0.0"));
        Read(reader, "App.Tests/App.Tests.csproj", Project("Altinn.App.Api", "9.0.0"));

        AppDescription description = reader.Build();

        Assert.Equal("App/App.csproj", description.AppProject?.Path.Value);
        Assert.Equal(("Altinn.App.Core", "8.0.0", 8), Package(description));
        Assert.Equal(
            ["Shared/Shared.csproj"],
            WellFormed(description.AppProject!).ProjectReferences.Select(p => p.Value)
        );
        Assert.Equal(
            ["Shared/Core/Core.csproj", "App/App.csproj"],
            WellFormed(description.Projects[3]).ProjectReferences.Select(p => p.Value)
        );
    }

    // A project that the app's project does not reference shows that the app is a forms app, but not which generation
    // it is written for. The same holds for one that it references only when a condition holds.
    [Theory]
    [InlineData("")]
    [InlineData("<ProjectReference Include=\"../Shared/Shared.csproj\" Condition=\"'$(OS)' == 'Windows_NT'\" />")]
    [InlineData("<ProjectReference Include=\"$(SharedProject)\" />")]
    [InlineData("<ProjectReference Include=\"../$(Group)/../Shared/Shared.csproj\" />")]
    [InlineData("<ProjectReference Include=\"../Shared/*.csproj\" />")]
    [InlineData("<ProjectReference Update=\"../Shared/Shared.csproj\" />")]
    public void Build_DoesNotTakeTheGenerationFromAProjectTheAppProjectDoesNotReference(string references)
    {
        var reader = new AppDescriptionReader();
        Read(reader, "App/App.csproj", $"<Project><ItemGroup>{references}</ItemGroup></Project>");
        Read(reader, "Shared/Shared.csproj", Project("Altinn.App.Core", "8.0.0"));
        Read(reader, "App.Tests/App.Tests.csproj", Project("Altinn.App.Api", "9.0.0"));

        var unknown = Assert.IsType<AppDescription.FormsApp.UnknownGeneration>(reader.Build());

        Assert.Equal(UnknownGenerationReason.NotReferencedByAppProject, unknown.Reason);
        Assert.Null(unknown.LibraryReference);
        Assert.Empty(WellFormed(unknown.AppProject!).ProjectReferences);
    }

    // Nothing says which project the app is built from, or that project cannot be read, so no project's package
    // says which generation the app is written for.
    [Theory]
    [InlineData("App/One.csproj", "App/Two.csproj", null)]
    [InlineData("App/App.csproj", "Shared/Shared.csproj", "not xml")]
    public void Build_TakesNoGenerationWhenTheAppProjectIsNotKnownOrNotRead(
        string first,
        string second,
        string? content
    )
    {
        var reader = new AppDescriptionReader();
        Read(reader, first, content ?? Project("Altinn.App.Api", "8.0.0"));
        Read(reader, second, Project("Altinn.App.Api", "9.0.0"));

        var unknown = Assert.IsType<AppDescription.FormsApp.UnknownGeneration>(reader.Build());

        Assert.Equal(UnknownGenerationReason.NotReferencedByAppProject, unknown.Reason);
        Assert.Equal(content is null, unknown.AppProject is null);
    }

    private const string SpecFile = "apiVersion: altinn.studio/v1\nkind: App\nspec:\n  runtimeVersion: 9\n";

    [Fact]
    public void Build_DescribesAnAppWithOnlyASpecFileAsACustomApp()
    {
        var reader = new AppDescriptionReader();
        Assert.False(reader.Needs(TestAppSource.Path("Dockerfile")));
        Read(reader, AppSpec.FilePath, SpecFile);

        var custom = Assert.IsType<AppDescription.CustomApp>(reader.Build());

        Assert.Equal(9, Assert.IsType<AppSpecFile.Present.Valid>(custom.SpecFile).Spec.RuntimeVersion?.Number);
    }

    [Fact]
    public void Build_DescribesACustomAppWithAnInvalidSpecFile()
    {
        var reader = new AppDescriptionReader();
        Read(reader, AppSpec.FilePath, "kind: App\n");

        var custom = Assert.IsType<AppDescription.CustomApp>(reader.Build());

        Assert.NotEmpty(Assert.IsType<AppSpecFile.Present.Invalid>(custom.SpecFile).Problems);
    }

    [Fact]
    public void Build_LeavesAnAppWithoutTheFileUnrecognized()
    {
        var reader = new AppDescriptionReader();
        Read(reader, "src/Service.csproj", Project("Some.Package", "1.0.0"));

        Assert.IsType<AppDescription.Unrecognized>(reader.Build());
    }

    [Theory]
    [InlineData("8.11.0", null)]
    [InlineData("8.11.0", SpecFile)]
    [InlineData("9.0.0", null)]
    [InlineData("9.0.0", SpecFile)]
    [InlineData("9.0.0", "kind: App\n")]
    public void Build_GivesAFormsAppWhatItHasAtTheSpecFile(string library, string? spec)
    {
        var reader = new AppDescriptionReader();
        Read(reader, "App/App.csproj", Project("Altinn.App.Api", library));
        if (spec is not null)
        {
            Read(reader, AppSpec.FilePath, spec);
        }

        AppSpecFile file = Assert.IsAssignableFrom<AppDescription.FormsApp>(reader.Build()).SpecFile;

        Assert.IsType(
            spec switch
            {
                null => typeof(AppSpecFile.Absent),
                SpecFile => typeof(AppSpecFile.Present.Valid),
                _ => typeof(AppSpecFile.Present.Invalid),
            },
            file
        );
    }

    [Fact]
    public void Build_KeepsAFormsAppWithAFrontendOfLaterThanV8AFormsApp()
    {
        var reader = new AppDescriptionReader();
        Read(reader, "App/views/Home/Index.cshtml", Index("5.0.0"));
        Read(reader, AppSpec.FilePath, SpecFile);

        var unknown = Assert.IsType<AppDescription.FormsApp.UnknownGeneration>(reader.Build());

        Assert.IsType<AppSpecFile.Present.Valid>(unknown.SpecFile);
    }

    [Fact]
    public void Read_GivesAFileThatIsNotUtf8AsInvalid()
    {
        var reader = new AppDescriptionReader();
        reader.Read(TestAppSource.Path(AppSpec.FilePath), new ReadOnlyMemory<byte>([0x61, 0xff, 0x0a]));

        var custom = Assert.IsType<AppDescription.CustomApp>(reader.Build());

        Assert.IsType<AppSpecProblem.NotUtf8>(
            Assert.Single(Assert.IsType<AppSpecFile.Present.Invalid>(custom.SpecFile).Problems)
        );
    }

    // Only the reader creates a description, so that a case cannot hold what contradicts it.
    [Fact]
    public void Descriptions_HaveNoPublicConstructors()
    {
        Type[] types =
        [
            .. typeof(AppDescription).GetNestedTypes(),
            .. typeof(AppDescription.FormsApp).GetNestedTypes(),
            .. typeof(ProjectDescription).GetNestedTypes(),
            .. typeof(AppSpecFile).GetNestedTypes(),
            .. typeof(AppSpecFile.Present).GetNestedTypes(),
            typeof(V9Description),
            typeof(FormsAppLibrary),
        ];

        Assert.Equal(22, types.Length);
        Assert.All(types, type => Assert.Empty(type.GetConstructors()));
    }

    // The layouts are those of apps deployed to production and tt02.
    [Theory]
    [InlineData("App/App.csproj", "App/App.csproj")]
    [InlineData("App/App.csproj;Tests/Tests.csproj", "App/App.csproj")]
    [InlineData("App.Tests/App.Tests.csproj;App/App.csproj", "App/App.csproj")]
    [InlineData("App/App.csproj;App/SSB.Utils.csproj", "App/App.csproj")]
    [InlineData("app/app.csproj", "app/app.csproj")]
    [InlineData("App/AltinnOkonomiRegelverk.csproj", "App/AltinnOkonomiRegelverk.csproj")]
    [InlineData(
        "App/Innsending.Planforslag.Web.csproj;Innsending.Planforslag.Web.Tests/Innsending.Planforslag.Web.Tests.csproj;"
            + "Innsending.Planforslag.XmlSchemaValidator/Innsending.Planforslag.XmlSchemaValidator.csproj",
        "App/Innsending.Planforslag.Web.csproj"
    )]
    [InlineData("Some.Api/Some.Api.csproj", "Some.Api/Some.Api.csproj")]
    [InlineData("App/One.csproj;App/Two.csproj", null)]
    [InlineData("Api/Api.csproj;Tests/Tests.csproj", null)]
    [InlineData("", null)]
    public void Build_FindsTheProjectTheAppIsBuiltFrom(string paths, string? expected)
    {
        var reader = new AppDescriptionReader();
        foreach (string path in paths.Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            Read(
                reader,
                path,
                "<Project><PropertyGroup><TargetFramework>net8.0</TargetFramework></PropertyGroup></Project>"
            );
        }

        AppDescription description = reader.Build();

        Assert.Equal(expected, description.AppProject?.Path.Value);
        Assert.Equal(expected is null ? null : "net8.0", description.TargetFramework);
        Assert.Equal(paths.Split(';', StringSplitOptions.RemoveEmptyEntries).Length, description.Projects.Count);
    }

    [Theory]
    [InlineData("Altinn.App.Api", "8.5.0", "Altinn.App.Api", 8)]
    [InlineData("altinn.app.core", "9.0.0-preview.3", "Altinn.App.Core", 9)]
    [InlineData("Altinn.App.Core.Experimental", "8.*", "Altinn.App.Core.Experimental", 8)]
    [InlineData("Newtonsoft.Json", "13.0.1", null, null)]
    [InlineData("Altinn.App.Models", "8.0.0", null, null)]
    [InlineData("Dibk.Ftpb.Common.AltinnApps", "8.0.0", null, null)]
    [InlineData("Altinn.App.Api", null, null, null)]
    // NuGet's versions of one to four numbers, and its floating versions.
    [InlineData("Altinn.App.Api", "8", "Altinn.App.Api", 8)]
    [InlineData("Altinn.App.Api", "8.5", "Altinn.App.Api", 8)]
    [InlineData("Altinn.App.Api", "8.5.0.0", "Altinn.App.Api", 8)]
    [InlineData("Altinn.App.Api", "[8.0.0,9.0.0)", "Altinn.App.Api", 8)]
    [InlineData("Altinn.App.Api", "(,9.0.0)", "Altinn.App.Api", null)]
    [InlineData("Altinn.App.Api", "*", "Altinn.App.Api", 0)]
    [InlineData("Altinn.App.Api", "1234567.0", "Altinn.App.Api", 1234567)]
    [InlineData("Altinn.App.Api", "8.5.*", "Altinn.App.Api", 8)]
    [InlineData("Altinn.App.Api", "9.0.0-*", "Altinn.App.Api", 9)]
    [InlineData("Altinn.App.Api", "9.0.0-preview.*", "Altinn.App.Api", 9)]
    [InlineData("Altinn.App.Api", "9.0.0-preview*", "Altinn.App.Api", 9)]
    [InlineData("Altinn.App.Api", "9.*-*", "Altinn.App.Api", 9)]
    [InlineData("Altinn.App.Api", "8.5+build", "Altinn.App.Api", 8)]
    // What only starts like a version names no major version.
    [InlineData("Altinn.App.Api", "9.broken", null, null)]
    [InlineData("Altinn.App.Api", "9.", null, null)]
    [InlineData("Altinn.App.Api", "9..0", null, null)]
    [InlineData("Altinn.App.Api", "9+", null, null)]
    [InlineData("Altinn.App.Api", "9.0.0-", null, null)]
    [InlineData("Altinn.App.Api", "9.0.0-.*", null, null)]
    [InlineData("Altinn.App.Api", "9.*.0", null, null)]
    [InlineData("Altinn.App.Api", "8.5.0.1", null, null)]
    [InlineData("Altinn.App.Api", "9.0.0.0.0", null, null)]
    [InlineData("Altinn.App.Api", "9.0.0+build*", null, null)]
    // NuGet has no floating version with build metadata, and none whose numbers float before a named pre-release.
    [InlineData("Altinn.App.Api", "9.*+build", null, null)]
    [InlineData("Altinn.App.Api", "9.0.0-*+build", null, null)]
    [InlineData("Altinn.App.Api", "9.0.*-rc", null, null)]
    [InlineData("Altinn.App.Api", "9.0.*-rc.*", "Altinn.App.Api", 9)]
    public void FormsAppLibrary_IsOnlyAReferenceToAFormsAppLibraryWhoseVersionNuGetReads(
        string name,
        string? version,
        string? expectedName,
        int? expectedLowestMajor
    )
    {
        bool parsed = FormsAppLibrary.TryParse(new PackageReference(name, version), out FormsAppLibrary? package);

        Assert.Equal(expectedName is not null, parsed);
        Assert.Equal(expectedName, package?.Name);
        Assert.Equal(expectedLowestMajor, package?.LowestMajor);
    }

    [Theory]
    [InlineData("8.5.0", "8.5.0")]
    [InlineData(
        "8.10.0-pr.4153.instance-contextual-layout-fetching.bffb1113",
        "8.10.0-pr.4153.instance-contextual-layout-fetching.bffb1113"
    )]
    [InlineData("9.0.0-preview.10", "9.0.0-preview.10")]
    [InlineData("8.*", null)]
    [InlineData("[8.5.0,9.0.0)", null)]
    [InlineData("8.5", "8.5.0")]
    [InlineData("08.5.0.0", "8.5.0")]
    [InlineData("[8.5.0]", "8.5.0")]
    public void FormsAppLibrary_HasASemanticVersionWhenItNamesOneVersion(string version, string? expected)
    {
        Assert.True(FormsAppLibrary.TryParse(new PackageReference("Altinn.App.Api", version), out var package));

        Assert.Equal(expected, package.SemanticVersion?.Value);
    }

    [Theory]
    [InlineData("Altinn.App.Api", false)]
    [InlineData("altinn.app.core", false)]
    [InlineData("Altinn.App.Api.Experimental", true)]
    [InlineData("Altinn.App.Core.Experimental", true)]
    public void FormsAppLibrary_KnowsTheOtherPackagesOfItsVersion(string name, bool experimental)
    {
        Assert.True(FormsAppLibrary.TryParse(new PackageReference(name, "8.7.0"), out var package));

        Assert.Equal(experimental, package.IsExperimental);
        Assert.Equal(
            FormsAppLibrary.LibraryPackageNames.Select(n => experimental ? n + ".Experimental" : n),
            package.VersionPackageNames
        );
        Assert.Contains(package.Name, package.VersionPackageNames);
    }

    [Fact]
    public void FormsAppLibrary_PackageNamesAreLibraryPackagesOrTheirBuildsOfAPullRequest()
    {
        Assert.Equal("Altinn.App.Api", FormsAppLibrary.LibraryPackageNames[0]);
        Assert.All(
            FormsAppLibrary.PackageNames,
            name =>
                Assert.Contains(
                    name.Replace(FormsAppLibrary.ExperimentalSuffix, "", StringComparison.Ordinal),
                    FormsAppLibrary.LibraryPackageNames
                )
        );
    }

    [Theory]
    [InlineData("Altinn.App.Core", true)]
    [InlineData("Altinn.App.PlatformServices", true)]
    [InlineData("Altinn.App.Core.Experimental", false)]
    [InlineData("altinn.app.core", false)]
    [InlineData("Altinn.App.Ai.Enrichment", false)]
    [InlineData(null, false)]
    public void FormsAppLibrary_IsLibraryAssembly_KnowsTheAssembliesOfEveryVersion(string? name, bool expected)
    {
        Assert.Equal(expected, FormsAppLibrary.IsLibraryAssembly(name));
    }

    [Fact]
    public void Build_ReadsOldStyleProjectsWithTheMsBuildNamespace()
    {
        var reader = new AppDescriptionReader();
        Read(
            reader,
            "App/App.csproj",
            """
            <?xml version="1.0" encoding="utf-8"?>
            <Project ToolsVersion="15.0" xmlns="http://schemas.microsoft.com/developer/msbuild/2003">
              <PropertyGroup><TargetFramework>netcoreapp3.1</TargetFramework></PropertyGroup>
              <ItemGroup><PackageReference Include="Altinn.App.Api" Version="3.1.4" /></ItemGroup>
            </Project>
            """
        );

        AppDescription description = reader.Build();

        Assert.Equal(("Altinn.App.Api", "3.1.4", 3), Package(description));
        Assert.Equal("netcoreapp3.1", description.TargetFramework);
    }

    [Theory]
    [InlineData(
        "Directory.Packages.props",
        "<Project><PropertyGroup><ManagePackageVersionsCentrally>true</ManagePackageVersionsCentrally></PropertyGroup>"
            + "<ItemGroup><PackageVersion Include=\"Altinn.App.Api\" Version=\"9.0.0\" /></ItemGroup></Project>",
        "<Project><ItemGroup><PackageReference Include=\"Altinn.App.Api\" /></ItemGroup></Project>"
    )]
    [InlineData(
        "Directory.Build.props",
        "<Project><PropertyGroup><Library>9.0.0</Library></PropertyGroup></Project>",
        "<Project><ItemGroup><PackageReference Include=\"Altinn.App.Api\" Version=\"$(Library)\" /></ItemGroup></Project>"
    )]
    public void Read_ForgetsPropsThatAreMalformedWhenReadAgain(string propsPath, string props, string project)
    {
        var reader = new AppDescriptionReader();
        Read(reader, "App/App.csproj", project);
        Read(reader, propsPath, props);
        Assert.IsType<AppDescription.FormsApp.V9>(reader.Build());

        Read(reader, propsPath, "not xml");

        var unknown = Assert.IsType<AppDescription.FormsApp.UnknownGeneration>(reader.Build());
        Assert.Null(unknown.LibraryReference?.Version);
    }

    [Theory]
    [InlineData("")]
    [InlineData("not xml")]
    [InlineData("<Project><ItemGroup><PackageReference Include=\"Altinn.App.Api\" Version=\"8.0.0\"></ItemGroup>")]
    [InlineData("<Project><!DOCTYPE x [<!ENTITY a \"b\">]></Project>")]
    [InlineData("<?xml version=\"1.0\"?><!DOCTYPE Project SYSTEM \"http://example.com/x.dtd\"><Project>&a;</Project>")]
    public void Build_TreatsMalformedProjectsAsMalformed(string content)
    {
        var reader = new AppDescriptionReader();
        Read(reader, "App/App.csproj", content);

        AppDescription description = reader.Build();

        Assert.IsType<ProjectDescription.Malformed>(Assert.Single(description.Projects));
        Assert.IsType<ProjectDescription.Malformed>(description.AppProject);
        Assert.Null(description.TargetFramework);
        Assert.IsType<AppDescription.Unrecognized>(description);
    }

    [Fact]
    public void Read_GivesTheSameDescriptionFromTextAsFromBytes()
    {
        var fromBytes = new AppDescriptionReader();
        var fromText = new AppDescriptionReader();
        string bom = "﻿";
        (string Path, string Content)[] files =
        [
            ("App/App.csproj", bom + "<?xml version=\"1.0\" encoding=\"utf-8\"?>" + AppProject),
            ("App/views/Home/Index.cshtml", Index("4.11.2")),
            ("Directory.Build.props", "<Project><PropertyGroup><X>1</X></PropertyGroup></Project>"),
        ];

        foreach ((string path, string content) in files)
        {
            Read(fromBytes, path, content);
            var parsed = TestAppSource.Path(path);
            Assert.True(fromText.Needs(parsed));
            fromText.Read(parsed, content);
        }

        var bytes = Assert.IsType<AppDescription.FormsApp.V8>(fromBytes.Build());
        Assert.Equal<AppDescription>(bytes, fromText.Build());
    }

    // A record compares a list it holds by reference, so the descriptions hold theirs as ValueList.
    [Fact]
    public void Build_GivesEqualDescriptionsOfTheSameFiles()
    {
        AppDescription Describe(string version, params string[] uiFolders)
        {
            var reader = new AppDescriptionReader();
            Read(reader, "App/App.csproj", Project("Altinn.App.Api", version));
            Read(reader, "App.Tests/App.Tests.csproj", AppProject);
            foreach (string folder in uiFolders)
            {
                Read(reader, $"App/ui/{folder}/Settings.json", "{}");
            }

            Assert.Equal(reader.Build(), reader.Build());
            return reader.Build();
        }

        Assert.Equal(Describe("9.0.0", "Task_1", "Task_2"), Describe("9.0.0", "Task_2", "Task_1"));
        Assert.Equal(
            Describe("9.0.0", "Task_1", "Task_2").GetHashCode(),
            Describe("9.0.0", "Task_2", "Task_1").GetHashCode()
        );
        Assert.NotEqual(Describe("9.0.0", "Task_1", "Task_2"), Describe("9.0.0", "Task_1"));
        Assert.NotEqual(Describe("9.0.0", "Task_1"), Describe("9.0.1", "Task_1"));
        Assert.Equal(Describe("8.0.0"), Describe("8.0.0"));
        Assert.Equal(Describe("latest"), Describe("latest"));
    }

    [Fact]
    public void Build_WithoutFilesDescribesNothing()
    {
        var description = Assert.IsType<AppDescription.Unrecognized>(new AppDescriptionReader().Build());

        Assert.Empty(description.Projects);
        Assert.Null(description.AppProject);
        Assert.Null(description.TargetFramework);
    }

    [Theory]
    [InlineData("App/App.csproj", true)]
    [InlineData("src/Other.CSPROJ", true)]
    [InlineData("Directory.Build.props", true)]
    [InlineData("App/Directory.Packages.props", true)]
    [InlineData("App/directory.packages.props", false)]
    [InlineData("directory.build.props", false)]
    [InlineData("App/views/Home/Index.cshtml", true)]
    [InlineData("App/ui/Task_1/Settings.json", true)]
    [InlineData("App/views/Home/Other.cshtml", false)]
    [InlineData("App/Directory.Build.targets", false)]
    [InlineData("App/App.csproj.user", false)]
    [InlineData("App/config/applicationmetadata.json", false)]
    public void Needs_OnlyTheFilesItReads(string path, bool expected)
    {
        Assert.Equal(expected, new AppDescriptionReader().Needs(TestAppSource.Path(path)));
    }

    private static (string, string, int) Package(AppDescription description) =>
        description switch
        {
            AppDescription.FormsApp.WithLibrary app => Package(app.Library),
            _ => throw new InvalidOperationException($"The version is unknown: {description}"),
        };

    private static (string, string, int) Package(FormsAppLibrary package) =>
        (package.Name, package.Version, Assert.IsType<int>(package.Major));

    private static ProjectDescription.WellFormed WellFormed(ProjectDescription project) =>
        Assert.IsType<ProjectDescription.WellFormed>(project);

    // The project files and the index page are read as a stream, so nesting does not use up the stack, as it did for
    // deployment/app.yaml.
    [Fact]
    public void Build_ReadsDeeplyNestedProjectAndPageFiles()
    {
        const int depth = 200_000;
        string nested =
            string.Concat(Enumerable.Repeat("<a>", depth)) + string.Concat(Enumerable.Repeat("</a>", depth));
        var reader = new AppDescriptionReader();
        Read(
            reader,
            "App/App.csproj",
            $"<Project><ItemGroup><PackageReference Include=\"Altinn.App.Api\" Version=\"8.1.0\">{nested}</PackageReference></ItemGroup><PropertyGroup><X>{nested}</X></PropertyGroup></Project>"
        );
        Read(reader, "App/views/Home/Index.cshtml", $"<html><body>{nested}{Index("4")}</body></html>");

        var description = Assert.IsType<AppDescription.FormsApp.V8>(reader.Build());

        Assert.Equal(("Altinn.App.Api", "8.1.0", 8), Package(description));
        Assert.Equal("4", description.FrontendVersion?.Value);
    }

    private static string Project(string package, string version) =>
        $"<Project><ItemGroup><PackageReference Include=\"{package}\" Version=\"{version}\" /></ItemGroup></Project>";

    private static string Index(string version) =>
        $"<html><body><script src=\"https://altinncdn.no/toolkits/altinn-app-frontend/{version}/altinn-app-frontend.js\"></script></body></html>";

    private static void Read(AppDescriptionReader reader, string path, string content)
    {
        var parsed = TestAppSource.Path(path);
        Assert.True(reader.Needs(parsed));
        reader.Read(parsed, new ReadOnlyMemory<byte>(Encoding.UTF8.GetBytes(content)));
    }
}
