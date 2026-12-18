using Altinn.Studio.Common.AppTesting;
using LibGit2Sharp;

namespace Studioctl.Tests.Upgrade;

/// <summary>
/// A Git repository that holds the Altinn.App libraries' source and an app that builds them, as the in-repo test apps
/// do: the app references the libraries' projects through the <c>Directory.Build.props</c> above its folder.
/// </summary>
internal sealed class LibrarySourceCheckout : IDisposable
{
    public const string AppFolder = "src/test/apps/example-app";

    private readonly AppFolder _checkout = new(TestApp.Empty());

    public LibrarySourceCheckout(string runtimeVersion = "9", bool repository = true)
    {
        Write(
            "src/test/apps/Directory.Build.props",
            """
            <Project>
              <ItemGroup>
                <ProjectReference Include="$(MSBuildThisFileDirectory)../../App/backend/src/Altinn.App.Api/Altinn.App.Api.csproj" />
                <ProjectReference Include="$(MSBuildThisFileDirectory)../../App/backend/src/Altinn.App.Core/Altinn.App.Core.csproj" />
              </ItemGroup>
            </Project>
            """
        );
        Write(
            "src/App/backend/src/Directory.Build.props",
            $"<Project><PropertyGroup><AltinnRuntimeVersion>{runtimeVersion}</AltinnRuntimeVersion></PropertyGroup></Project>"
        );
        Write("src/App/backend/src/Altinn.App.Api/Altinn.App.Api.csproj", "<Project Sdk=\"Microsoft.NET.Sdk\" />");
        Write("src/App/backend/src/Altinn.App.Core/Altinn.App.Core.csproj", "<Project Sdk=\"Microsoft.NET.Sdk\" />");
        Write(
            AppFolder + "/App/App.csproj",
            "<Project Sdk=\"Microsoft.NET.Sdk.Web\"><PropertyGroup><TargetFramework>net11.0</TargetFramework></PropertyGroup></Project>"
        );
        Write(AppFolder + "/Dockerfile", "FROM scratch\n");
        if (repository)
            Repository.Init(_checkout.Root);
    }

    public string Root => _checkout.Root;

    public string App => _checkout.PathOf(AppFolder);

    public void Write(string path, string text) => _checkout.Write(path, text);

    public void Dispose() => _checkout.Dispose();
}
