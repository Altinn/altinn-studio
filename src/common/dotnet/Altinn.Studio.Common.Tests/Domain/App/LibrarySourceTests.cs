using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Altinn.Studio.Common.Domain.App;
using Xunit;

namespace Altinn.Studio.Common.Tests.Domain.App;

// Altinn.Studio.Common has an Assert of its own, which the enclosing namespace would find first.
using Assert = Xunit.Assert;

// An app that builds the Altinn.App libraries from their source, in the checkout that holds both: what the reader asks
// for outside the app's folder, the case it describes, and the decisions on it.
public sealed class LibrarySourceTests
{
    private const string AppFolder = "src/test/apps/example-app";
    private const string Api = "src/App/backend/src/Altinn.App.Api/Altinn.App.Api.csproj";
    private const string Core = "src/App/backend/src/Altinn.App.Core/Altinn.App.Core.csproj";
    private const string ApiFromApp = "../../../App/backend/src/Altinn.App.Api/Altinn.App.Api.csproj";
    private const string CoreFromApp = "../../../App/backend/src/Altinn.App.Core/Altinn.App.Core.csproj";

    private const string AppProject = """
        <Project Sdk="Microsoft.NET.Sdk.Web">
          <PropertyGroup>
            <TargetFramework>net11.0</TargetFramework>
          </PropertyGroup>
        </Project>
        """;

    // As src/test/apps/Directory.Build.props references the libraries for every test app.
    private const string TestAppsProps = """
        <Project>
          <ItemGroup>
            <ProjectReference Include="$(MSBuildThisFileDirectory)../../App/backend/src/Altinn.App.Api/Altinn.App.Api.csproj" />
            <ProjectReference Include="$(MSBuildThisFileDirectory)../../App/backend/src/Altinn.App.Core/Altinn.App.Core.csproj" />
          </ItemGroup>
        </Project>
        """;

    private const string LibraryProject = """
        <Project Sdk="Microsoft.NET.Sdk">
          <PropertyGroup>
            <TargetFramework>net11.0</TargetFramework>
          </PropertyGroup>
          <Import Project="../../../../common/dotnet/Altinn.Studio.Common.Sources.props" />
        </Project>
        """;

    private static readonly RuntimeVersion _nine = Version(9);

    [Fact]
    public void Build_DescribesATestAppThatReferencesTheLibrariesThroughTheDirectoryBuildPropsAboveIt()
    {
        var app = Assert.IsType<AppDescription.FormsApp.LibrarySource>(Describe(Checkout()));

        Assert.Equal(_nine, app.RuntimeVersion);
        Assert.Equal(9, app.LibraryMajor);
        Assert.Equal([ApiFromApp, CoreFromApp], app.LibraryProjects);
        Assert.Null(app.LibraryReference);
        Assert.Equal("App/App.csproj", app.AppProject?.Path.Value);
    }

    [Theory]
    [InlineData("../../../../App/backend/src/Altinn.App.Api/Altinn.App.Api.csproj")]
    [InlineData(@"..\..\..\..\App\backend\src\Altinn.App.Api\Altinn.App.Api.csproj")]
    [InlineData(@"..\../..\..\App/backend\src\.\Altinn.App.Api\Altinn.App.Api.csproj")]
    [InlineData("$(MSBuildThisFileDirectory)../../../../App/backend/src/Altinn.App.Api/Altinn.App.Api.csproj")]
    [InlineData(@"$(MSBuildProjectDirectory)\..\..\..\..\App\backend\src\Altinn.App.Api\Altinn.App.Api.csproj")]
    public void Build_ResolvesAReferenceInTheAppsProjectWithEitherSeparator(string reference)
    {
        var checkout = Checkout(props: null);
        checkout[AppFolder + "/App/App.csproj"] = ProjectReferencing(reference);

        var app = Assert.IsType<AppDescription.FormsApp.LibrarySource>(Describe(checkout));

        Assert.Equal(_nine, app.RuntimeVersion);
        Assert.Equal([ApiFromApp], app.LibraryProjects);
    }

    [Fact]
    public void Build_FindsTheLibrariesThroughAProjectTheAppReferences()
    {
        var checkout = Checkout(props: null);
        checkout[AppFolder + "/App/App.csproj"] = ProjectReferencing("../Shared/Shared.csproj");
        checkout[AppFolder + "/Shared/Shared.csproj"] = ProjectReferencing(
            "../../../../App/backend/src/Altinn.App.Core/Altinn.App.Core.csproj"
        );

        var app = Assert.IsType<AppDescription.FormsApp.LibrarySource>(Describe(checkout));

        Assert.Equal([CoreFromApp], app.LibraryProjects);
    }

    [Fact]
    public void NeedsOutside_AsksForTheDirectoryBuildPropsAboveTheAppFirstAndThenForTheReferencedProjects()
    {
        var checkout = Checkout();
        var reader = ReadApp(checkout, foldersAbove: 3);

        Assert.Equal(
            ["../Directory.Build.props", "../../Directory.Build.props", "../../../Directory.Build.props"],
            reader.NeedsOutside().Select(path => path.Value)
        );
        Assert.Empty(reader.NeedsOutside());
        reader.Read(OutsidePath("../Directory.Build.props"), Bytes(checkout["src/test/apps/Directory.Build.props"]));

        Assert.Equal(
            [
                ApiFromApp,
                "../../../App/backend/src/Altinn.App.Api/Directory.Build.props",
                "../../../App/backend/src/Directory.Build.props",
                "../../../App/backend/Directory.Build.props",
                "../../../App/Directory.Build.props",
                CoreFromApp,
                "../../../App/backend/src/Altinn.App.Core/Directory.Build.props",
            ],
            reader.NeedsOutside().Select(path => path.Value)
        );
    }

    [Fact]
    public void Build_LeavesTheAppAsItIsWithoutTheFilesOutsideItsFolder()
    {
        var checkout = Checkout();

        Assert.IsType<AppDescription.Unrecognized>(Describe(checkout, foldersAbove: 0));
        Assert.IsType<AppDescription.Unrecognized>(Describe(checkout, foldersAbove: 2));
    }

    [Fact]
    public void Build_LeavesTheAppAsItIsWhenTheCheckoutHasNoLibraryProjects()
    {
        var checkout = Checkout();
        checkout.Remove(Api);
        checkout.Remove(Core);

        Assert.IsType<AppDescription.Unrecognized>(Describe(checkout));
    }

    [Fact]
    public void Build_LeavesTheAppAsItIsWhenTheLibrariesDeclareNoRuntimeVersion()
    {
        var checkout = Checkout(
            libraryProps: Props("<PackageDefaultBaseVersion>9.0.0-preview.0</PackageDefaultBaseVersion>")
        );

        Assert.IsType<AppDescription.Unrecognized>(Describe(checkout));
    }

    [Theory]
    [InlineData("<AltinnRuntimeVersion>nine</AltinnRuntimeVersion>")]
    [InlineData("<AltinnRuntimeVersion>8</AltinnRuntimeVersion>")]
    [InlineData("<AltinnRuntimeVersion Condition=\"'$(X)' == ''\">9</AltinnRuntimeVersion>")]
    public void Build_LeavesTheAppAsItIsWhenTheRuntimeVersionIsNotOneThatCanBeRead(string property)
    {
        Assert.IsType<AppDescription.Unrecognized>(Describe(Checkout(libraryProps: Props(property))));
    }

    [Fact]
    public void Build_LeavesTheAppAsItIsWhenTheLibraryProjectsDeclareDifferentRuntimeVersions()
    {
        var checkout = Checkout();
        checkout[Core] = Props("<AltinnRuntimeVersion>10</AltinnRuntimeVersion>");

        Assert.IsType<AppDescription.Unrecognized>(Describe(checkout));
    }

    [Fact]
    public void Build_ReadsTheRuntimeVersionAProjectSetsAfterItsDirectoryBuildProps()
    {
        var checkout = Checkout();
        checkout[Api] = Props("<AltinnRuntimeVersion>10</AltinnRuntimeVersion>");
        checkout[Core] = Props("<AltinnRuntimeVersion>10</AltinnRuntimeVersion>");

        var app = Assert.IsType<AppDescription.FormsApp.LibrarySource>(Describe(checkout));

        Assert.Equal(Version(10), app.RuntimeVersion);
    }

    [Fact]
    public void Build_GivesNoLibraryMajorWhenTheSourceSetsNoDefaultVersion()
    {
        var checkout = Checkout(libraryProps: Props("<AltinnRuntimeVersion>9</AltinnRuntimeVersion>"));

        Assert.Null(Assert.IsType<AppDescription.FormsApp.LibrarySource>(Describe(checkout)).LibraryMajor);
    }

    [Fact]
    public void Build_NeverAsksForAFileAboveTheCheckoutsRoot()
    {
        var checkout = Checkout(props: null);
        checkout[AppFolder + "/App/App.csproj"] = ProjectReferencing(
            "../../../../../../App/backend/src/Altinn.App.Api/Altinn.App.Api.csproj"
        );
        var asked = new List<string>();

        Assert.IsType<AppDescription.Unrecognized>(Describe(checkout, asked: asked));
        Assert.DoesNotContain(asked, path => path.StartsWith("../../../../../", StringComparison.Ordinal));
        Assert.Equal(4, asked.Count);
    }

    [Fact]
    public void Build_TakesAnAltinnAppPackageOverTheLibrariesSource()
    {
        var checkout = Checkout();
        checkout[AppFolder + "/App/App.csproj"] =
            "<Project><ItemGroup><PackageReference Include=\"Altinn.App.Api\" Version=\"9.0.0\" /></ItemGroup></Project>";

        Assert.IsType<AppDescription.FormsApp.LibraryV9OrLater>(Describe(checkout));
    }

    [Fact]
    public void Build_KeepsAnAppWithAppYamlAFormsApp()
    {
        var checkout = Checkout();
        checkout[AppFolder + "/" + AppSpec.FilePath] = "apiVersion: altinn.studio/v1\nkind: App\n";

        var app = Assert.IsType<AppDescription.FormsApp.LibrarySource>(Describe(checkout));

        Assert.IsType<AppSpecFile.Present.Valid>(app.SpecFile);
    }

    [Fact]
    public void DecideRuntimeVersion_GivesTheRuntimeVersionTheSourceDeclares()
    {
        AppDescription app = Describe(Checkout());

        var decided = Assert.IsType<RuntimeVersionDecision.OnRuntimeVersion>(
            app.DecideRuntimeVersion(TestContract.Value)
        );
        Assert.Equal(_nine, decided.Version);
        Assert.Same(AppSpec.Default, decided.Spec);
        Assert.Equal(
            _nine,
            Assert
                .IsType<RuntimeVersionDecision.OnRuntimeVersion>(app.DecideRuntimeVersion(TestContract.Value, _nine))
                .Version
        );
    }

    [Fact]
    public void DecideRuntimeVersion_RefusesADeclaredVersionThatIsNotTheSources()
    {
        var checkout = Checkout(libraryProps: Props("<AltinnRuntimeVersion>10</AltinnRuntimeVersion>"));
        AppDescription app = Describe(checkout);

        var refusal = Assert.IsType<RuntimeVersionRefusal.OfDeclaredVersion.NotOfLibraryProject>(
            Refusal(app.DecideRuntimeVersion(TestContract.Value, _nine))
        );
        Assert.Equal((_nine, Version(10)), (refusal.Declared, refusal.InProject));
        Assert.Equal(
            Version(10),
            Assert
                .IsType<RuntimeVersionRefusal.OfLibraryProject.Unknown>(
                    Refusal(app.DecideRuntimeVersion(TestContract.Value))
                )
                .InProject
        );
        Assert.IsType<RuntimeVersionRefusal.OfDeclaredVersion.Unknown>(
            Refusal(app.DecideRuntimeVersion(TestContract.Value, Version(11)))
        );
    }

    [Fact]
    public void DecideRuntimeVersion_RefusesARuntimeVersionInAppYaml()
    {
        var checkout = Checkout();
        checkout[AppFolder + "/" + AppSpec.FilePath] =
            "apiVersion: altinn.studio/v1\nkind: App\nspec:\n  runtimeVersion: 9\n";

        var refusal = Assert.IsType<RuntimeVersionRefusal.OfLibraryProject.SetInSpecFile>(
            Refusal(Describe(checkout).DecideRuntimeVersion(TestContract.Value))
        );
        Assert.Equal((_nine, _nine), (refusal.InProject, refusal.InSpecFile));
    }

    [Fact]
    public void DecideRuntimeVersion_RefusesAnIndexPageThatLoadsTheFrontendOfV8()
    {
        var checkout = Checkout();
        checkout[AppFolder + "/" + AppPaths.Index] =
            "<script src=\"https://altinncdn.no/toolkits/altinn-app-frontend/4/altinn-app-frontend.js\"></script>";

        var refusal = Assert.IsType<RuntimeVersionRefusal.OfLibraryProject.FrontendOfV8>(
            Refusal(Describe(checkout).DecideRuntimeVersion(TestContract.Value))
        );
        Assert.Equal("4", refusal.Frontend.Value);
    }

    [Fact]
    public void AcceptRelease_RefusesAnAppOnTheLibrariesSource()
    {
        var checkout = Checkout();
        checkout[AppFolder + "/Dockerfile"] = "FROM scratch\n";

        var refused = Assert.IsType<ReleaseDecision.RefusedLibrarySource>(
            Describe(checkout).AcceptRelease(TestContract.Value)
        );
        Assert.Equal([ApiFromApp, CoreFromApp], refused.Projects);
    }

    [Fact]
    public void AcceptRelease_RefusesForAnExportAttributeAndAnInvalidAppYamlFirst()
    {
        var checkout = Checkout();
        checkout[AppFolder + "/" + AppSpec.FilePath] = "kind: [";
        Assert.IsType<ReleaseDecision.RefusedSpec>(Describe(checkout).AcceptRelease(TestContract.Value));

        checkout[AppFolder + "/.gitattributes"] = "App/App.csproj export-ignore\n";
        Assert.IsType<ReleaseDecision.RefusedExportAttributes>(Describe(checkout).AcceptRelease(TestContract.Value));
    }

    // A checkout with the app at AppFolder, the libraries' projects and their Directory.Build.props.
    private static Dictionary<string, string> Checkout(string? props = TestAppsProps, string? libraryProps = null)
    {
        var files = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [AppFolder + "/App/App.csproj"] = AppProject,
            [Api] = LibraryProject,
            [Core] = LibraryProject,
            ["src/App/backend/src/Directory.Build.props"] =
                libraryProps
                ?? Props(
                    "<PackageDefaultBaseVersion>9.0.0-preview.0</PackageDefaultBaseVersion>"
                        + "<AltinnRuntimeVersion>9</AltinnRuntimeVersion>",
                    imports: "<Import Project=\"../Directory.Build.props\" />"
                ),
            ["src/App/backend/Directory.Build.props"] = Props("<AltinnRuntimeVersion>8</AltinnRuntimeVersion>"),
        };
        if (props is not null)
        {
            files["src/test/apps/Directory.Build.props"] = props;
        }

        return files;
    }

    private static string Props(string properties, string imports = "") =>
        $"<Project>{imports}<PropertyGroup>{properties}</PropertyGroup></Project>";

    private static string ProjectReferencing(string reference) =>
        $"<Project Sdk=\"Microsoft.NET.Sdk.Web\"><ItemGroup><ProjectReference Include=\"{reference}\" /></ItemGroup></Project>";

    // Describes the app as a host that holds the checkout does: the app's own files, then those outside it.
    private static AppDescription Describe(
        Dictionary<string, string> checkout,
        int foldersAbove = 4,
        List<string>? asked = null
    )
    {
        var reader = ReadApp(checkout, foldersAbove);
        reader.ReadOutside(path =>
        {
            asked?.Add(path.Value);
            return checkout.TryGetValue(InCheckout(path), out string? content) ? Encoding.UTF8.GetBytes(content) : null;
        });
        return reader.Build();
    }

    private static AppDescriptionReader ReadApp(Dictionary<string, string> checkout, int foldersAbove)
    {
        var reader = new AppDescriptionReader(foldersAbove);
        foreach ((string path, string content) in checkout.OrderBy(file => file.Key, StringComparer.Ordinal))
        {
            if (
                path.StartsWith(AppFolder + "/", StringComparison.Ordinal)
                && AppPath.Parse(path.Substring(AppFolder.Length + 1)) is { } inApp
                && reader.Needs(inApp)
            )
            {
                reader.Read(inApp, Encoding.UTF8.GetBytes(content));
            }
        }

        return reader;
    }

    private static string InCheckout(OutsidePath path)
    {
        var segments = AppFolder.Split('/').ToList();
        segments.RemoveRange(segments.Count - path.Up, path.Up);
        segments.Add(path.Down.Value);
        return string.Join("/", segments);
    }

    private static OutsidePath OutsidePath(string value)
    {
        var reader = new AppDescriptionReader(foldersAbove: 4);
        return reader.NeedsOutside().Single(path => path.Value == value);
    }

    private static ReadOnlyMemory<byte> Bytes(string content) => Encoding.UTF8.GetBytes(content);

    private static RuntimeVersionRefusal Refusal(RuntimeVersionDecision decision) =>
        Assert.IsType<RuntimeVersionDecision.Refused>(decision).Refusal;

    private static RuntimeVersion Version(int number) =>
        RuntimeVersion.TryCreate(number, out RuntimeVersion version)
            ? version
            : throw new ArgumentException(null, nameof(number));
}
