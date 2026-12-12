using System.Text;
using System.Xml.Linq;
using Altinn.Studio.Cli.Upgrade;
using Altinn.Studio.Cli.Upgrade.v8Tov9;
using Altinn.Studio.Common.AppTesting;
using Altinn.Studio.Common.Domain.App;
using Altinn.Studio.StudioctlServer.Studioctl;

namespace Studioctl.Tests.Upgrade.v8Tov9;

/// <summary>
/// The upgrade renames an app's assembly from Altinn.App to Altinn.Application, as 167 apps in production have it,
/// with the files that start the assembly and the code that loads it by name.
/// </summary>
public sealed class AssemblyNameMigrationTests : IDisposable
{
    private readonly TempAppFolder _app = new();

    public void Dispose() => _app.Dispose();

    private string ProjectFile => Path.Combine(_app.Root, AppPaths.Project);

    private void Write(string file, string content) => _app.WriteRepository(TestApp.Empty().WithFile(file, content));

    private string Read(string file) => File.ReadAllText(Path.Combine(_app.Root, file));

    private string? Property(string name) => XDocument.Load(ProjectFile).Descendants(name).SingleOrDefault()?.Value;

    private Task<MigrationResult> Migrate() =>
        TempAppFolder.ApplyAsync(
            AssemblyNameMigration.Plan(_app.Root, ProjectFile, TestContext.Current.CancellationToken)
        );

    [Fact]
    public async Task PlanningTheRenamePreservesAllInputsAndProposesTheProjectLast()
    {
        var source = TestApp
            .Empty()
            .WithFile(
                AppPaths.Project,
                "<Project><PropertyGroup><AssemblyName>Altinn.App</AssemblyName></PropertyGroup></Project>"
            )
            .WithFile(AppPaths.Dockerfile, "ENTRYPOINT [\"dotnet\", \"Altinn.App.dll\"]\n")
            .WithFile(AppPaths.Program, "\uFEFFvar assembly = Assembly.Load(\"Altinn.App\");");
        _app.WriteRepository(source);

        var plan = await AssemblyNameMigration.Plan(_app.Root, ProjectFile, TestContext.Current.CancellationToken);

        Assert.Equal(
            [AppPaths.Dockerfile, AppPaths.Program, AppPaths.Project],
            plan.Edits.Select(edit => UpgradeEvidence.Relative(_app.Root, edit.Path))
        );
        foreach (var edit in plan.Edits)
        {
            var path = UpgradeEvidence.Relative(_app.Root, edit.Path);
            Assert.Equal(source.ReadBytes(path), edit.Expected);
            Assert.Equal(edit.Expected, await File.ReadAllBytesAsync(edit.Path, TestContext.Current.CancellationToken));
        }
        var code = Assert.Single(
            plan.Edits,
            edit => UpgradeEvidence.Relative(_app.Root, edit.Path) == AppPaths.Program
        );
        Assert.NotNull(code.Proposed);
        Assert.True(code.Proposed.AsSpan().StartsWith(Encoding.UTF8.Preamble));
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

        var result = await Migrate();

        Assert.False(result.RequiresManualFollowUp);
        Assert.Equal("Altinn.Application", Property("AssemblyName"));
        Assert.Equal("Altinn.App", Property("RootNamespace"));
        Assert.Contains(
            result.Messages,
            m =>
                m.Status == UpgradeMessageStatus.Ok
                && m.Text.StartsWith("Assembly renamed from Altinn.App to Altinn.Application", StringComparison.Ordinal)
        );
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
        Write("App/Dockerfile", "CMD dotnet Altinn.App.dll\n");
        Write(".vscode/launch.json", """{ "program": "${workspaceFolder}/App/bin/Debug/net8.0/Altinn.App.dll" }""");

        var result = await Migrate();

        Assert.Equal(
            "FROM mcr.microsoft.com/dotnet/aspnet:8.0-alpine AS final\nCOPY Altinn.App.Core.dll .\nENTRYPOINT [\"dotnet\", \"Altinn.Application.dll\"]\n",
            Read("Dockerfile")
        );
        Assert.Equal("CMD dotnet Altinn.Application.dll\n", Read("App/Dockerfile"));
        Assert.Equal(
            """{ "program": "${workspaceFolder}/App/bin/Debug/net8.0/Altinn.Application.dll" }""",
            Read(".vscode/launch.json")
        );
        Assert.Contains(
            new UpgradeMessage("Dockerfile starts Altinn.Application.dll", UpgradeMessageStatus.Ok),
            result.Messages
        );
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
                private static readonly Assembly _verbatim = Assembly.Load(@"Altinn.App");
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

        var result = await Migrate();

        Assert.Equal(
            """
            namespace Altinn.App.Configuration;

            public static class XsdValidatorConfig
            {
                private static readonly Assembly _xsdAssembly = Assembly.Load("Altinn.Application");
                private static readonly Assembly _verbatim = Assembly.Load(@"Altinn.Application");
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
        var usages = result.Findings.Where(f => f.Code == "project.assemblyUsages").ToArray();
        Assert.Equal(
            ["App/Configuration/XsdValidatorConfig.cs", "Tests/PrefillTest.cs"],
            usages.Select(f => f.Subject)
        );
        Assert.Equal([5, 6], usages[0].Evidence.Select(e => e.Line));
        Assert.Equal([2, 3], usages[1].Evidence.Select(e => e.Line));
        Assert.All(
            usages,
            finding =>
            {
                Assert.Equal(new AssemblyRename("Altinn.App", "Altinn.Application"), finding.Detail);
                Assert.All(finding.Evidence, location => Assert.Equal(finding.Subject, location.Path));
            }
        );

        var configuration = Path.Combine("App", "Configuration", "XsdValidatorConfig.cs");
        var test = Path.Combine("Tests", "PrefillTest.cs");
        foreach (var location in new[] { $"{configuration}:5", $"{test}:2", $"{test}:3" })
        {
            Assert.Contains(
                new UpgradeMessage($"{location} names the assembly Altinn.Application", UpgradeMessageStatus.Ok),
                result.Messages
            );
        }
    }

    // The upgrade's C# steps write a file from the code they read before the first of them, so the step runs before the
    // upgrade reads any code. Here the implicit usings step rewrites the file after it.
    [Fact]
    public async Task TheUpgradesLaterStepsKeepTheRenamedCode()
    {
        Write(
            "App/App.csproj",
            """
            <Project Sdk="Microsoft.NET.Sdk.Web">
              <PropertyGroup>
                <TargetFramework>net8.0</TargetFramework>
                <AssemblyName>Altinn.App</AssemblyName>
              </PropertyGroup>
              <ItemGroup>
                <PackageReference Include="Altinn.App.Api" Version="8.6.5" />
                <PackageReference Include="Altinn.App.Core" Version="8.6.5" />
              </ItemGroup>
            </Project>
            """
        );
        Write(
            "App/Program.cs",
            """
            using System;

            var assembly = Assembly.Load("Altinn.App");

            """
        );

        var report = new UpgradeReport();
        await OfflineUpgrade.Run(_app.Root, report);

        Assert.Equal("Assembly name", report.RenderedSteps[0].Name);
        Assert.Equal(
            """
            var assembly = Assembly.Load("Altinn.Application");

            """,
            Read("App/Program.cs")
        );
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
        var dockerfile = Path.Combine(_app.Root, "Dockerfile");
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
        var latin1 = Encoding.Latin1.GetBytes(content);
        _app.WriteRepository(TestApp.Empty().WithFile(file, latin1));

        var result = await Migrate();

        Assert.True(result.RequiresManualFollowUp);
        var action = Assert.Single(result.Findings, finding => finding.RequiresManualWork);
        Assert.Equal(
            file == "Dockerfile" ? "project.assemblyLaunchEncoding" : "project.assemblySourceEncoding",
            action.Code
        );
        Assert.Equal(file, Assert.Single(action.Evidence).Path);
        Assert.Equal(
            latin1,
            await File.ReadAllBytesAsync(Path.Combine(_app.Root, file), TestContext.Current.CancellationToken)
        );
        Assert.Contains(
            $"{file.Replace('/', Path.DirectorySeparatorChar)} is not UTF-8",
            Assert.Single(result.Todos),
            StringComparison.Ordinal
        );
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

        var result = await Migrate();

        Assert.False(result.RequiresManualFollowUp);
        Assert.Equal(project, Read("App/App.csproj"));
        Assert.Equal(dockerfile, Read("Dockerfile"));
        Assert.Equal(code, Read("App/Code.cs"));
        Assert.Equal(
            new UpgradeMessage("The assembly is not named Altinn.App", UpgradeMessageStatus.Skip),
            Assert.Single(result.Messages)
        );
    }
}
