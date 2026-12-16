using System.Text;
using Altinn.Studio.Cli.UpgradeV2;
using Altinn.Studio.Cli.UpgradeV2.V8ToV9;
using Altinn.Studio.Common.AppTesting;
using Altinn.Studio.Common.Domain.App;

namespace Studioctl.Tests.UpgradeV2;

public sealed class AssemblyNameTests
{
    private const string Id = "project.assemblyName";

    private static Task<UpgradeRun> Run(TestApp app, params IMigration[] extra) =>
        UpgradeRun.Of(app, [new AssemblyName(), .. extra]);

    [Fact]
    public async Task ReleaseKeepsItsOwnAssemblyName()
    {
        const string project = """
            <Project>
              <PropertyGroup><AssemblyName>Altinn.App</AssemblyName></PropertyGroup>
              <PropertyGroup Condition="'$(Configuration)' == 'Release'">
                <AssemblyName>Service</AssemblyName>
              </PropertyGroup>
            </Project>
            """;
        var run = await Run(TestApp.Empty().WithFile(AppPaths.Project, project));

        Assert.Equal(
            project.Replace("Altinn.App", "Altinn.Application", StringComparison.Ordinal),
            run.Text(AppPaths.Project)
        );
        Assert.Equal("project.assemblyRenamed", Assert.Single(run.Step(Id).Findings).Code);
    }

    [Fact]
    public async Task TheAssemblyIsRenamedAndKeepsItsRootNamespace()
    {
        var app = TestApp
            .Empty()
            .WithFile(
                AppPaths.Project,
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

        var run = await Run(app);

        var project = run.Text(AppPaths.Project);
        Assert.Contains("<AssemblyName>Altinn.Application</AssemblyName>", project, StringComparison.Ordinal);
        Assert.Contains("<RootNamespace>Altinn.App</RootNamespace>", project, StringComparison.Ordinal);
        var step = run.Step(Id);
        Assert.Equal(StepStatus.Completed, step.Status);
        var finding = Assert.Single(step.Findings);
        Assert.Equal((FindingKind.Changed, "project.assemblyRenamed"), (finding.Kind, finding.Code));
    }

    // The SDK gives a project without a root namespace its file's name, App, whatever the assembly is named.
    [Fact]
    public async Task AProjectWithoutARootNamespaceKeepsTheSdksDefault()
    {
        var app = TestApp
            .Empty()
            .WithFile(
                AppPaths.Project,
                """
                <Project Sdk="Microsoft.NET.Sdk.Web">
                  <PropertyGroup>
                    <AssemblyName>Altinn.App</AssemblyName>
                  </PropertyGroup>
                </Project>
                """
            );

        var run = await Run(app);

        var project = run.Text(AppPaths.Project);
        Assert.Contains("<AssemblyName>Altinn.Application</AssemblyName>", project, StringComparison.Ordinal);
        Assert.DoesNotContain("RootNamespace", project, StringComparison.Ordinal);
    }

    [Fact]
    public async Task TheDockerfilesAndVsCodeLaunchConfigurationsStartTheRenamedAssembly()
    {
        var app = TestApp
            .Empty()
            .WithFile(
                AppPaths.Project,
                "<Project><PropertyGroup><AssemblyName>Altinn.App</AssemblyName></PropertyGroup></Project>"
            )
            .WithFile(
                AppPaths.Dockerfile,
                "FROM mcr.microsoft.com/dotnet/aspnet:8.0-alpine AS final\nCOPY Altinn.App.Core.dll .\nENTRYPOINT [\"dotnet\", \"Altinn.App.dll\"]\n"
            )
            .WithFile("App/Dockerfile", "CMD dotnet Altinn.App.dll\n")
            .WithFile(
                AppPaths.VsCodeLaunch,
                """
                {
                    "version": "0.2.0",
                    "configurations": [
                        {
                            // Launch web app
                            "name": ".NET Core Launch (web)",
                            "program": "${workspaceFolder}/App/bin/Debug/net8.0/Altinn.App.dll",
                        }
                    ]
                }
                """
            )
            .WithFile(
                "App/.vscode/launch.json",
                """{ "program": "${workspaceFolder}/App/bin/Debug/net8.0/Altinn.App.dll" }"""
            );

        var run = await Run(app);

        Assert.Equal(
            "FROM mcr.microsoft.com/dotnet/aspnet:8.0-alpine AS final\nCOPY Altinn.App.Core.dll .\nENTRYPOINT [\"dotnet\", \"Altinn.Application.dll\"]\n",
            run.Text(AppPaths.Dockerfile)
        );
        Assert.Equal("CMD dotnet Altinn.Application.dll\n", run.Text("App/Dockerfile"));
        Assert.Equal(
            """
            {
                "version": "0.2.0",
                "configurations": [
                    {
                        // Launch web app
                        "name": ".NET Core Launch (web)",
                        "program": "${workspaceFolder}/App/bin/Debug/net8.0/Altinn.Application.dll",
                    }
                ]
            }
            """,
            run.Text(AppPaths.VsCodeLaunch)
        );
        Assert.Equal(
            """{ "program": "${workspaceFolder}/App/bin/Debug/net8.0/Altinn.Application.dll" }""",
            run.Text("App/.vscode/launch.json")
        );
        var step = run.Step(Id);
        Assert.Equal(StepStatus.Completed, step.Status);
        var launchFindings = step.Findings.Where(f => f.Code == "project.assemblyLaunchFile").ToArray();
        Assert.Equal(4, launchFindings.Length);
        Assert.Contains(launchFindings, f => f.Message == "Dockerfile starts Altinn.Application.dll.");
    }

    [Fact]
    public async Task CodeThatLooksUpTheAssemblyByNameFollowsAndPreservesBom()
    {
        const string buildOutput = "var asm = \",Altinn.App\";";
        var app = TestApp
            .Empty()
            .WithFile(
                AppPaths.Project,
                "<Project><PropertyGroup><AssemblyName>Altinn.App</AssemblyName></PropertyGroup></Project>"
            )
            .WithFile(
                "App/Configuration/XsdValidatorConfig.cs",
                "\uFEFF"
                    + """
                    namespace Altinn.App.Configuration;

                    public static class XsdValidatorConfig
                    {
                        private static readonly Assembly _xsdAssembly = Assembly.Load("Altinn.App");
                        private static readonly Assembly _verbatim = Assembly.Load(@"Altinn.App");
                    }
                    """
            )
            .WithFile(
                "Tests/PrefillTest.cs",
                """
                var ns = "Altinn.App.Models.";
                var asm = ",Altinn.App";
                var model = Type.GetType("Altinn.App.Models.Model, Altinn.App", true);
                var core = Type.GetType("Altinn.App.Core.Features.IInstantiation,Altinn.App.Core", true);
                var interp = $"Altinn.App.Models.{name}, Altinn.App";
                """
            )
            .WithFile("Tests/obj/Debug/Generated.cs", buildOutput);

        var run = await Run(app);

        var configFile = run.Result.Find(AppPath.Parse("App/Configuration/XsdValidatorConfig.cs"));
        Assert.NotNull(configFile);
        Assert.True(configFile.Content.Bytes.Span.StartsWith(Encoding.UTF8.Preamble));
        Assert.Equal(
            """
            namespace Altinn.App.Configuration;

            public static class XsdValidatorConfig
            {
                private static readonly Assembly _xsdAssembly = Assembly.Load("Altinn.Application");
                private static readonly Assembly _verbatim = Assembly.Load(@"Altinn.Application");
            }
            """,
            run.Text("App/Configuration/XsdValidatorConfig.cs")
        );
        Assert.Equal(
            """
            var ns = "Altinn.App.Models.";
            var asm = ",Altinn.Application";
            var model = Type.GetType("Altinn.App.Models.Model, Altinn.Application", true);
            var core = Type.GetType("Altinn.App.Core.Features.IInstantiation,Altinn.App.Core", true);
            var interp = $"Altinn.App.Models.{name}, Altinn.Application";
            """,
            run.Text("Tests/PrefillTest.cs")
        );
        Assert.Equal(buildOutput, run.Text("Tests/obj/Debug/Generated.cs"));

        var usages = run.Step(Id).Findings.Where(f => f.Code == "project.assemblyUsages").ToArray();
        Assert.Equal(
            [
                new Evidence(AppPath.Parse("App/Configuration/XsdValidatorConfig.cs"), 5, "Altinn.App"),
                new Evidence(AppPath.Parse("App/Configuration/XsdValidatorConfig.cs"), 6, "Altinn.App"),
                new Evidence(AppPath.Parse("Tests/PrefillTest.cs"), 2, "Altinn.App"),
                new Evidence(AppPath.Parse("Tests/PrefillTest.cs"), 3, "Altinn.App"),
                new Evidence(AppPath.Parse("Tests/PrefillTest.cs"), 5, "Altinn.App"),
            ],
            usages.Select(f => Assert.Single(f.Evidence))
        );
    }

    [Fact]
    public async Task LaterCSharpMigrationsKeepTheRenamedCode()
    {
        var app = TestApp
            .Empty()
            .WithFile(
                AppPaths.Project,
                """
                <Project Sdk="Microsoft.NET.Sdk.Web">
                  <PropertyGroup>
                    <TargetFramework>net8.0</TargetFramework>
                    <AssemblyName>Altinn.App</AssemblyName>
                  </PropertyGroup>
                </Project>
                """
            )
            .WithFile(
                AppPaths.Program,
                """
                using System;

                var assembly = Assembly.Load("Altinn.App");

                """
            );

        var run = await UpgradeRun.Of(
            UpgradeRun.Snapshot(app).Given(V8Project.Value, null),
            new AssemblyName(),
            new ImplicitUsings(),
            new RedundantUsings()
        );

        Assert.Equal(
            """
            var assembly = Assembly.Load("Altinn.Application");

            """,
            run.Text(AppPaths.Program)
        );
    }

    [Fact]
    public async Task NonUtf8CSharpFileKeepsItsEncodingAndIsRenamed()
    {
        var latin1 = Encoding.Latin1.GetBytes("// æ\nvar assembly = Assembly.Load(\"Altinn.App\");");
        var app = TestApp
            .Empty()
            .WithFile(
                AppPaths.Project,
                "<Project><PropertyGroup><AssemblyName>Altinn.App</AssemblyName></PropertyGroup></Project>"
            )
            .WithFile("Tests/Legacy.cs", latin1);

        var run = await Run(app);

        Assert.Equal(StepStatus.Completed, run.Step(Id).Status);
        var file = run.Result.Find(AppPath.Parse("Tests/Legacy.cs"));
        Assert.NotNull(file);
        Assert.Equal(
            Encoding.Latin1.GetBytes("// æ\nvar assembly = Assembly.Load(\"Altinn.Application\");"),
            file.Content.Bytes.ToArray()
        );
    }

    [Fact]
    public async Task NonUtf8DockerfileReportsManualReadingProblemAndBlocksMigration()
    {
        var latin1 = Encoding.Latin1.GetBytes("ENTRYPOINT [\"dotnet\", \"Altinn.App.dll\"] # æ\n");
        const string project =
            "<Project><PropertyGroup><AssemblyName>Altinn.App</AssemblyName></PropertyGroup></Project>";
        var app = TestApp.Empty().WithFile(AppPaths.Project, project).WithFile(AppPaths.Dockerfile, latin1);

        var run = await Run(app);

        var read = run.Step(Scheduler.ReadingId);
        Assert.Equal(StepStatus.Manual, read.Status);
        Assert.Contains(read.Findings, f => f.Evidence.Any(e => e.Path == AppPath.Parse(AppPaths.Dockerfile)));
        Assert.Equal(StepStatus.Blocked, run.Step(Id).Status);
        Assert.Equal(project, run.Text(AppPaths.Project));
    }

    [Fact]
    public async Task AnAppWithAnotherAssemblyNameIsLeftAlone()
    {
        const string project =
            "<Project><PropertyGroup><AssemblyName>Altinn.Application</AssemblyName></PropertyGroup></Project>";
        const string dockerfile = "ENTRYPOINT [\"dotnet\", \"Altinn.Application.dll\"]\n";
        const string code = "var asm = \",Altinn.App\";";
        var app = TestApp
            .Empty()
            .WithFile(AppPaths.Project, project)
            .WithFile(AppPaths.Dockerfile, dockerfile)
            .WithFile("App/Code.cs", code);

        var run = await Run(app);

        var step = run.Step(Id);
        Assert.Equal(StepStatus.Completed, step.Status);
        Assert.Empty(step.ChangedFiles);
        Assert.Empty(step.Findings);
        Assert.Equal(project, run.Text(AppPaths.Project));
        Assert.Equal(dockerfile, run.Text(AppPaths.Dockerfile));
        Assert.Equal(code, run.Text("App/Code.cs"));
    }

    [Fact]
    public async Task ApplyingAReadOnlyDockerfileLeavesProjectAndLaunchFilesUntouched()
    {
        var source = TestApp
            .Empty()
            .WithFile(
                AppPaths.Project,
                "<Project><PropertyGroup><AssemblyName>Altinn.App</AssemblyName></PropertyGroup></Project>"
            )
            .WithFile(AppPaths.VsCodeLaunch, """{ "program": "App/bin/Debug/net8.0/Altinn.App.dll" }""")
            .WithFile(AppPaths.Dockerfile, "ENTRYPOINT [\"dotnet\", \"Altinn.App.dll\"]\n");
        using var folder = new AppFolder(source);
        var plan = await new UpgradeEngine().Plan(
            new UpgradeRequest(folder.Root, new TestUpgrade(new AssemblyName())),
            token: TestContext.Current.CancellationToken
        );
        var dockerfilePath = folder.PathOf(AppPaths.Dockerfile);
        File.SetAttributes(dockerfilePath, FileAttributes.ReadOnly);
        try
        {
            Assert.ThrowsAny<UnauthorizedAccessException>(() =>
                plan.Apply(token: TestContext.Current.CancellationToken)
            );
            Assert.Contains("<AssemblyName>Altinn.App</AssemblyName>", folder.Text(AppPaths.Project));
        }
        finally
        {
            File.SetAttributes(dockerfilePath, FileAttributes.Normal);
        }

        var retry = await new UpgradeEngine().Plan(
            new UpgradeRequest(folder.Root, new TestUpgrade(new AssemblyName())),
            token: TestContext.Current.CancellationToken
        );
        retry.Apply(token: TestContext.Current.CancellationToken);

        Assert.Contains("<AssemblyName>Altinn.Application</AssemblyName>", folder.Text(AppPaths.Project));
        Assert.Equal("ENTRYPOINT [\"dotnet\", \"Altinn.Application.dll\"]\n", folder.Text(AppPaths.Dockerfile));
        Assert.Equal(
            """{ "program": "App/bin/Debug/net8.0/Altinn.Application.dll" }""",
            folder.Text(AppPaths.VsCodeLaunch)
        );
    }
}
