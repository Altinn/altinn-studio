using System.Xml.Linq;
using Altinn.Studio.Cli.Upgrade;
using Altinn.Studio.Cli.Upgrade.v8Tov9;

namespace Studioctl.Tests.Upgrade.v8Tov9;

/// <summary>
/// The upgrade renames an app's assembly from Altinn.App to Altinn.Application, as 167 apps in production have it,
/// with the root namespace and the files that start the assembly.
/// </summary>
public sealed class AssemblyNameMigrationTests : IDisposable
{
    private readonly string _app = Directory.CreateTempSubdirectory("assembly-name-").FullName;

    public void Dispose() => Directory.Delete(_app, recursive: true);

    private string ProjectFile => Path.Combine(_app, "App", "App.csproj");

    private void Write(string file, string content)
    {
        var path = Path.Combine(_app, file);
        Directory.CreateDirectory(Path.Combine(_app, Path.GetDirectoryName(file) ?? ""));
        File.WriteAllText(path, content);
    }

    private string Read(string file) => File.ReadAllText(Path.Combine(_app, file));

    private string? Property(string name) => XDocument.Load(ProjectFile).Descendants(name).SingleOrDefault()?.Value;

    private async Task<(int ExitCode, string Output)> Migrate()
    {
        using var output = new StringWriter();
        using (UpgradeConsole.Use(output, TextWriter.Null))
        {
            var exitCode = await AssemblyNameMigration.Migrate(_app, ProjectFile);
            return (exitCode, output.ToString());
        }
    }

    [Fact]
    public async Task TheAssemblyIsRenamedAndKeepsItsRootNamespace()
    {
        Write(
            "App/App.csproj",
            """
            <Project Sdk="Microsoft.NET.Sdk.Web">
              <PropertyGroup>
                <TargetFramework>net8.0</TargetFramework>
                <AssemblyName>Altinn.App</AssemblyName>
                <RootNamespace>Altinn.App</RootNamespace>
              </PropertyGroup>
            </Project>
            """
        );

        var (exitCode, output) = await Migrate();

        Assert.Equal(0, exitCode);
        Assert.Equal("Altinn.Application", Property("AssemblyName"));
        Assert.Equal("Altinn.App", Property("RootNamespace"));
        Assert.Contains("Assembly renamed from Altinn.App to Altinn.Application", output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AProjectWithoutARootNamespaceGetsTheOldAssemblyNameAsIt()
    {
        Write(
            "App/App.csproj",
            """
            <Project Sdk="Microsoft.NET.Sdk.Web">
              <PropertyGroup>
                <AssemblyName>Altinn.App</AssemblyName>
              </PropertyGroup>
            </Project>
            """
        );

        await Migrate();

        Assert.Equal("Altinn.Application", Property("AssemblyName"));
        Assert.Equal("Altinn.App", Property("RootNamespace"));
    }

    [Fact]
    public async Task TheDockerfileAndTheLaunchConfigurationStartTheRenamedAssembly()
    {
        Write(
            "App/App.csproj",
            "<Project><PropertyGroup><AssemblyName>Altinn.App</AssemblyName></PropertyGroup></Project>"
        );
        Write(
            "Dockerfile",
            "FROM mcr.microsoft.com/dotnet/aspnet:8.0-alpine AS final\nCOPY Altinn.App.Core.dll .\nENTRYPOINT [\"dotnet\", \"Altinn.App.dll\"]\n"
        );
        Write(".vscode/launch.json", """{ "program": "${workspaceFolder}/App/bin/Debug/net8.0/Altinn.App.dll" }""");

        var (_, output) = await Migrate();

        Assert.Equal(
            "FROM mcr.microsoft.com/dotnet/aspnet:8.0-alpine AS final\nCOPY Altinn.App.Core.dll .\nENTRYPOINT [\"dotnet\", \"Altinn.Application.dll\"]\n",
            Read("Dockerfile")
        );
        Assert.Equal(
            """{ "program": "${workspaceFolder}/App/bin/Debug/net8.0/Altinn.Application.dll" }""",
            Read(".vscode/launch.json")
        );
        Assert.Contains("Dockerfile starts Altinn.Application.dll", output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AnAppWithAnotherAssemblyNameIsLeftAlone()
    {
        const string project =
            "<Project><PropertyGroup><AssemblyName>Altinn.Application</AssemblyName></PropertyGroup></Project>";
        const string dockerfile = "ENTRYPOINT [\"dotnet\", \"Altinn.Application.dll\"]\n";
        Write("App/App.csproj", project);
        Write("Dockerfile", dockerfile);

        var (exitCode, output) = await Migrate();

        Assert.Equal(0, exitCode);
        Assert.Equal(project, Read("App/App.csproj"));
        Assert.Equal(dockerfile, Read("Dockerfile"));
        Assert.Contains("The assembly is not named Altinn.App", output, StringComparison.Ordinal);
    }
}
