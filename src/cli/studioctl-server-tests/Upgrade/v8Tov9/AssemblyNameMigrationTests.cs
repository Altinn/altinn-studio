using System.Text;
using System.Xml.Linq;
using Altinn.Studio.Cli.Upgrade;
using Altinn.Studio.Cli.Upgrade.v8Tov9;
using Altinn.Studio.Cli.Upgrade.v8Tov9.CSharpApiMigration;

namespace Studioctl.Tests.Upgrade.v8Tov9;

/// <summary>
/// The upgrade renames an app's assembly from Altinn.App to Altinn.Application, as 167 apps in production have it,
/// with the files that start the assembly and the code that loads it by name.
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

    private async Task<(int ExitCode, string Output)> Migrate(CSharpSourceScanner? scanner = null)
    {
        using var output = new StringWriter();
        using (UpgradeConsole.Use(output, TextWriter.Null))
        {
            var exitCode = await AssemblyNameMigration.Migrate(
                _app,
                ProjectFile,
                scanner ?? CSharpSourceScanner.ForProject(ProjectFile)
            );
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

    // The SDK gives a project without a root namespace its file's name, App, whatever the assembly is named.
    [Fact]
    public async Task AProjectWithoutARootNamespaceKeepsTheSdksDefault()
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
        Assert.Null(Property("RootNamespace"));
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
    public async Task CodeThatLooksUpTheAssemblyByNameFollows()
    {
        Write(
            "App/App.csproj",
            "<Project><PropertyGroup><AssemblyName>Altinn.App</AssemblyName></PropertyGroup></Project>"
        );
        Write(
            "App/Configuration/XsdValidatorConfig.cs",
            """
            namespace Altinn.App.Configuration;

            public static class XsdValidatorConfig
            {
                private static readonly Assembly _xsdAssembly = Assembly.Load("Altinn.App");
            }
            """
        );
        Write(
            "Tests/PrefillTest.cs",
            """
            var ns = "Altinn.App.Models.";
            var asm = ",Altinn.App";
            var model = Type.GetType("Altinn.App.Models.Model, Altinn.App", true);
            var core = Type.GetType("Altinn.App.Core.Features.IInstantiation,Altinn.App.Core", true);
            """
        );
        const string buildOutput = "var asm = \",Altinn.App\";";
        Write("Tests/obj/Debug/Generated.cs", buildOutput);

        var (_, output) = await Migrate();

        Assert.Equal(
            """
            namespace Altinn.App.Configuration;

            public static class XsdValidatorConfig
            {
                private static readonly Assembly _xsdAssembly = Assembly.Load("Altinn.Application");
            }
            """,
            Read("App/Configuration/XsdValidatorConfig.cs")
        );
        Assert.Equal(
            """
            var ns = "Altinn.App.Models.";
            var asm = ",Altinn.Application";
            var model = Type.GetType("Altinn.App.Models.Model, Altinn.Application", true);
            var core = Type.GetType("Altinn.App.Core.Features.IInstantiation,Altinn.App.Core", true);
            """,
            Read("Tests/PrefillTest.cs")
        );
        Assert.Equal(buildOutput, Read("Tests/obj/Debug/Generated.cs"));
        var configuration = Path.Combine("App", "Configuration", "XsdValidatorConfig.cs");
        var test = Path.Combine("Tests", "PrefillTest.cs");
        Assert.Contains($"{configuration}:5 names the assembly Altinn.Application", output, StringComparison.Ordinal);
        Assert.Contains($"{test}:2 names the assembly Altinn.Application", output, StringComparison.Ordinal);
        Assert.Contains($"{test}:3 names the assembly Altinn.Application", output, StringComparison.Ordinal);
    }

    // The upgrade's later C# steps write a file from what the scanner has of it, which would put the old name back.
    [Fact]
    public async Task TheScannerHasTheRewrittenCode()
    {
        Write(
            "App/App.csproj",
            "<Project><PropertyGroup><AssemblyName>Altinn.App</AssemblyName></PropertyGroup></Project>"
        );
        Write("App/Program.cs", "var assembly = Assembly.Load(\"Altinn.App\");");
        var scanner = CSharpSourceScanner.ForProject(ProjectFile);
        Assert.Single(scanner.Files);

        await Migrate(scanner);

        const string renamed = "var assembly = Assembly.Load(\"Altinn.Application\");";
        Assert.Equal(renamed, Read("App/Program.cs"));
        Assert.Equal(renamed, Assert.Single(scanner.Files).Root.ToFullString());
    }

    [Fact]
    public async Task AnUpgradeStoppedBeforeTheProjectFileIsRenamedRenamesTheRestWhenItRunsAgain()
    {
        Write(
            "App/App.csproj",
            "<Project><PropertyGroup><AssemblyName>Altinn.App</AssemblyName></PropertyGroup></Project>"
        );
        Write(".vscode/launch.json", """{ "program": "App/bin/Debug/net8.0/Altinn.App.dll" }""");
        Write("Dockerfile", "ENTRYPOINT [\"dotnet\", \"Altinn.App.dll\"]\n");
        var dockerfile = Path.Combine(_app, "Dockerfile");
        File.SetAttributes(dockerfile, FileAttributes.ReadOnly);

        await Assert.ThrowsAnyAsync<UnauthorizedAccessException>(() => Migrate());
        Assert.Equal("Altinn.App", Property("AssemblyName"));

        File.SetAttributes(dockerfile, FileAttributes.Normal);
        await Migrate();

        Assert.Equal("Altinn.Application", Property("AssemblyName"));
        Assert.Equal("ENTRYPOINT [\"dotnet\", \"Altinn.Application.dll\"]\n", Read("Dockerfile"));
        Assert.Equal("""{ "program": "App/bin/Debug/net8.0/Altinn.Application.dll" }""", Read(".vscode/launch.json"));
    }

    [Theory]
    [InlineData("Dockerfile", "ENTRYPOINT [\"dotnet\", \"Altinn.App.dll\"] # æ\n")]
    [InlineData("Tests/Legacy.cs", "// æ\nvar assembly = Assembly.Load(\"Altinn.App\");")]
    public async Task AFileThatIsNotUtf8IsLeftToChangeByHand(string file, string content)
    {
        Write(
            "App/App.csproj",
            "<Project><PropertyGroup><AssemblyName>Altinn.App</AssemblyName></PropertyGroup></Project>"
        );
        Directory.CreateDirectory(Path.Combine(_app, Path.GetDirectoryName(file) ?? ""));
        var latin1 = Encoding.Latin1.GetBytes(content);
        await File.WriteAllBytesAsync(Path.Combine(_app, file), latin1, TestContext.Current.CancellationToken);

        var (exitCode, output) = await Migrate();

        Assert.Equal(3, exitCode);
        Assert.Equal(
            latin1,
            await File.ReadAllBytesAsync(Path.Combine(_app, file), TestContext.Current.CancellationToken)
        );
        Assert.Contains($"{file} is not UTF-8", output, StringComparison.Ordinal);
        Assert.Equal("Altinn.Application", Property("AssemblyName"));
    }

    [Fact]
    public async Task AnAppWithAnotherAssemblyNameIsLeftAlone()
    {
        const string project =
            "<Project><PropertyGroup><AssemblyName>Altinn.Application</AssemblyName></PropertyGroup></Project>";
        const string dockerfile = "ENTRYPOINT [\"dotnet\", \"Altinn.Application.dll\"]\n";
        const string code = "var asm = \",Altinn.App\";";
        Write("App/App.csproj", project);
        Write("Dockerfile", dockerfile);
        Write("App/Code.cs", code);

        var (exitCode, output) = await Migrate();

        Assert.Equal(0, exitCode);
        Assert.Equal(project, Read("App/App.csproj"));
        Assert.Equal(dockerfile, Read("Dockerfile"));
        Assert.Equal(code, Read("App/Code.cs"));
        Assert.Contains("The assembly is not named Altinn.App", output, StringComparison.Ordinal);
    }
}
