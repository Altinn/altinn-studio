using Altinn.Studio.Cli.Upgrade;
using Altinn.Studio.Cli.Upgrade.V8ToV9;
using Altinn.Studio.Common.AppTesting;

namespace Studioctl.Tests.Upgrade;

public sealed class AppConfigurationCallsTests
{
    private const string Id = "csharp.appConfigurationCalls";
    private const string Program = "App/Program.cs";

    private static readonly Lazy<CSharpProject> _v8 = new(() =>
        TestProject.Referencing(
            (
                "Altinn.App.Core",
                """
                namespace Altinn.App.Core.Extensions;

                public static class ConfigurationBuilderExtensions
                {
                    public static void LoadAppConfig(
                        this Microsoft.Extensions.Configuration.IConfigurationBuilder builder,
                        string[]? args = null
                    ) { }
                }
                """
            ),
            (
                "Altinn.App.Api",
                """
                namespace Altinn.App.Api.Extensions;

                public static class HostBuilderExtensions
                {
                    public static void AddAzureKeyVaultAsConfigProvider(
                        this Microsoft.AspNetCore.Builder.WebApplicationBuilder builder
                    ) { }
                }
                """
            ),
            ("Library", "namespace Library; public class Settings { }")
        )
    );

    // Without the project the migration has only what the files say. With it, the compiler says what a name means. The
    // usings are those the web SDK imports in every file of an app.
    private static Task<UpgradeRun> Run(TestApp app, bool compiled) =>
        UpgradeRun.Of(
            V8App.Snapshot(
                app.WithFile(
                    "App/Usings.cs",
                    """
                    global using Microsoft.AspNetCore.Builder;
                    global using Microsoft.Extensions.Configuration;
                    global using Microsoft.Extensions.Hosting;
                    """
                ),
                compiled,
                () => _v8.Value
            ),
            new AppConfigurationCalls()
        );

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RemovesTheCallsAndWhatTheyLeaveEmpty(bool compiled)
    {
        var app = TestApp
            .Empty()
            .WithFile(
                Program,
                """
                using Altinn.App.Core.Extensions;

                WebApplicationBuilder builder = WebApplication.CreateBuilder(args);

                if (!builder.Environment.IsDevelopment())
                    builder.Configuration.AddJsonFile("vault.json");
                else
                    builder.Configuration.AddUserSecrets<Program>();

                if (builder.Environment.IsDevelopment())
                {
                    builder.Configuration.AddUserSecrets<Program>(optional: false);
                }

                builder.WebHost.ConfigureAppConfiguration((_, config) =>
                {
                    // The app's own settings stay.
                    config.LoadAppConfig(args);
                    config.AddJsonFile("own.json");
                });
                builder.WebHost.ConfigureAppConfiguration((_, config) =>
                {
                    config.LoadAppConfig(args);
                    config.AddUserSecrets<Program>();
                });
                builder.WebHost.ConfigureAppConfiguration((_, config) => config.LoadAppConfig(args));
                builder.Configuration.AddUserSecrets<Library.Settings>();
                """
            );

        var run = await Run(app, compiled);

        Assert.Equal(
            """
            using Altinn.App.Core.Extensions;

            WebApplicationBuilder builder = WebApplication.CreateBuilder(args);

            if (!builder.Environment.IsDevelopment())
                builder.Configuration.AddJsonFile("vault.json");

            builder.WebHost.ConfigureAppConfiguration((_, config) =>
            {
                // The app's own settings stay.
                config.AddJsonFile("own.json");
            });
            builder.Configuration.AddUserSecrets<Library.Settings>();
            """,
            run.Text(Program)
        );
        var step = run.Step(Id);
        Assert.Equal(StepStatus.Completed, step.Status);
        Assert.Equal(6, step.Findings.Count);
        Assert.All(step.Findings, finding => Assert.Equal(FindingKind.Changed, finding.Kind));
        Assert.Equal(new Evidence(AppPath(Program), 8, "AddUserSecrets"), step.Findings[0].Evidence[0]);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RemovesTheKeyVaultConfigurationProviderAndWhatItLeavesEmpty(bool compiled)
    {
        var app = TestApp
            .Empty()
            .WithFile(
                Program,
                """
                using Altinn.App.Api.Extensions;

                WebApplicationBuilder builder = WebApplication.CreateBuilder(args);

                if (!builder.Environment.IsDevelopment())
                {
                    builder.AddAzureKeyVaultAsConfigProvider();
                }
                else
                {
                    builder.Configuration.AddUserSecrets<Program>();
                }

                if (!builder.Environment.IsDevelopment())
                    builder.AddAzureKeyVaultAsConfigProvider();

                WebApplication app = builder.Build();
                """
            );

        var run = await Run(app, compiled);

        Assert.Equal(
            """
            using Altinn.App.Api.Extensions;

            WebApplicationBuilder builder = WebApplication.CreateBuilder(args);

            WebApplication app = builder.Build();
            """,
            run.Text(Program)
        );
        var step = run.Step(Id);
        Assert.Equal(3, step.Findings.Count);
        Assert.All(step.Findings, finding => Assert.Equal(FindingKind.Changed, finding.Kind));
        Assert.Contains(
            step.Findings,
            finding => finding.Evidence[0] == new Evidence(AppPath(Program), 7, "AddAzureKeyVaultAsConfigProvider")
        );
    }

    [Fact]
    public async Task WithoutTheProjectAKeyVaultCallWhoseNamespaceTheFileDoesNotImportIsLeftForAPerson()
    {
        const string code = """
            WebApplicationBuilder builder = WebApplication.CreateBuilder(args);
            builder.AddAzureKeyVaultAsConfigProvider();
            """;

        var run = await Run(TestApp.Empty().WithFile(Program, code), compiled: false);

        Assert.Equal(code, run.Text(Program));
        var finding = Assert.Single(run.Step(Id).Findings);
        Assert.Equal(("csharp.rewrite.appConfigurationCall.manual", FindingKind.Manual), (finding.Code, finding.Kind));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task LeavesTheAppsOwnMethodsAndTheSecretsOfAnotherAssembly(bool compiled)
    {
        const string code = """
            using Altinn.App.Core.Extensions;

            public static class Setup
            {
                public static void LoadAppConfig(this Microsoft.Extensions.Configuration.IConfigurationBuilder builder) { }

                public static void Configure(Microsoft.Extensions.Configuration.IConfigurationManager configuration)
                {
                    configuration.LoadAppConfig();
                    configuration.AddUserSecrets<Library.Settings>();
                }
            }
            """;

        var run = await Run(TestApp.Empty().WithFile("App/Setup.cs", code), compiled);

        Assert.Equal(code, run.Text("App/Setup.cs"));
        Assert.Empty(run.Step(Id).Findings);
    }

    [Fact]
    public async Task WithoutTheProjectACallWhoseNamespaceTheFileDoesNotImportIsLeftForAPerson()
    {
        const string code = """
            WebApplicationBuilder builder = WebApplication.CreateBuilder(args);
            builder.Configuration.LoadAppConfig(args);
            """;

        var run = await Run(TestApp.Empty().WithFile(Program, code), compiled: false);

        Assert.Equal(code, run.Text(Program));
        var finding = Assert.Single(run.Step(Id).Findings);
        Assert.Equal(("csharp.rewrite.appConfigurationCall.manual", FindingKind.Manual), (finding.Code, finding.Kind));
    }

    [Fact]
    public async Task WithoutTheProjectACallWhoseNamespaceTheProjectFileImportsIsRemoved()
    {
        var app = TestApp
            .Empty()
            .WithFile(
                "App/App.csproj",
                """
                <Project Sdk="Microsoft.NET.Sdk.Web">
                  <ItemGroup>
                    <Using Include="Altinn.App.Core.Extensions" />
                  </ItemGroup>
                </Project>
                """
            )
            .WithFile(
                Program,
                """
                WebApplicationBuilder builder = WebApplication.CreateBuilder(args);
                builder.Configuration.LoadAppConfig(args);

                """
            );

        var run = await Run(app, compiled: false);

        Assert.Equal("WebApplicationBuilder builder = WebApplication.CreateBuilder(args);\n", run.Text(Program));
        var finding = Assert.Single(run.Step(Id).Findings);
        Assert.Equal(("csharp.rewrite.appConfigurationCall", FindingKind.Changed), (finding.Code, finding.Kind));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ACallInsideAnExpressionIsLeftForAPerson(bool compiled)
    {
        const string code = """
            WebApplicationBuilder builder = WebApplication.CreateBuilder(args);
            builder.Configuration.AddUserSecrets<Program>().AddJsonFile("own.json");
            """;

        var run = await Run(TestApp.Empty().WithFile(Program, code), compiled);

        Assert.Equal(code, run.Text(Program));
        var finding = Assert.Single(run.Step(Id).Findings);
        Assert.Equal(("csharp.rewrite.appConfigurationCall.manual", FindingKind.Manual), (finding.Code, finding.Kind));
        Assert.Equal(new Evidence(AppPath(Program), 2, "AddUserSecrets"), finding.Evidence[0]);
    }

    [Fact]
    public async Task LeavesAnAppWithoutTheCallsAlone()
    {
        const string code = """
            WebApplicationBuilder builder = WebApplication.CreateBuilder(args);
            builder.WebHost.ConfigureAppWebHost(args);
            """;

        var run = await Run(TestApp.Empty().WithFile(Program, code), compiled: false);

        Assert.Equal(code, run.Text(Program));
        Assert.Empty(run.Step(Id).Findings);
    }

    [Fact]
    public async Task TheRegisteredMigrationRemovesTheCalls()
    {
        var app = TestApp
            .Empty()
            .WithFile(
                Program,
                """
                using Altinn.App.Core.Extensions;

                WebApplicationBuilder builder = WebApplication.CreateBuilder(args);
                builder.WebHost.ConfigureAppConfiguration((_, config) => config.LoadAppConfig(args));

                """
            );
        var migration = new V8ToV9Upgrade().Migrations().Single(m => m.Id == Id);

        var run = await UpgradeRun.Of(
            V8App.WithoutProject(app),
            new TestMigration("project.framework", m => m.Runs(_ => { })),
            migration
        );

        Assert.Equal(
            """
            using Altinn.App.Core.Extensions;

            WebApplicationBuilder builder = WebApplication.CreateBuilder(args);

            """,
            run.Text(Program)
        );
    }

    private static Altinn.Studio.Common.Domain.App.AppPath AppPath(string path) =>
        Altinn.Studio.Common.Domain.App.AppPath.Parse(path);
}
