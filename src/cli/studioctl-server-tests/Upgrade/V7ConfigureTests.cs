using Altinn.Studio.Cli.Upgrade;
using Altinn.Studio.Cli.Upgrade.V7ToV8;
using Altinn.Studio.Common.AppTesting;

namespace Studioctl.Tests.Upgrade;

public sealed class V7ConfigureTests
{
    private const string Path = "App/Program.cs";

    private static Task<UpgradeRun> Run(string code) =>
        UpgradeRun.Of(
            UpgradeRun.Snapshot(TestApp.Empty().WithFile(Path, code)).Given(V7Code.Analysis, null),
            new V7Configure()
        );

    [Fact]
    public async Task ReplacesStandardMiddlewareAndKeepsCustomStatements()
    {
        var run = await Run(
            """
            using Altinn.App.Api.Extensions;
            void Configure()
            {
                if (app.Environment.IsDevelopment()) { app.UseDeveloperExceptionPage(); }
                var applicationId = AppId();
                if (ready) { app.UseSwagger(); }
                foreach (var plugin in plugins) plugin.Install(app);
                app.UseDefaultSecurityHeaders();
                app.UseRouting();
                app.UseStaticFiles('/' + applicationId);
                app.UseAuthentication();
                app.UseAuthorization();
                app.UseEndpoints(endpoints => { endpoints.MapControllers(); });
                app.UseHealthChecks("/health");
            }
            """
        );
        Assert.Equal(
            """
            using Altinn.App.Api.Extensions;
            void Configure()
            {
                var applicationId = AppId();
                if (ready) { app.UseSwagger(); }
                foreach (var plugin in plugins) plugin.Install(app);
                app.UseAltinnAppCommonConfiguration();
            }
            """,
            run.Text(Path)
        );
        Assert.Equal("csharp.commonConfiguration", Assert.Single(run.Findings).Code);
    }

    [Fact]
    public async Task TheBlankLineAfterARemovedFirstStatementGoesWithIt()
    {
        var run = await Run(
            """
            using Altinn.App.Api.Extensions;
            void Configure()
            {
                if (app.Environment.IsDevelopment())
                {
                    app.UseDeveloperExceptionPage();
                }

                var applicationId = AppId();
                app.UseRouting();
            }
            """
        );
        Assert.Equal(
            """
            using Altinn.App.Api.Extensions;
            void Configure()
            {
                var applicationId = AppId();
                app.UseAltinnAppCommonConfiguration();
            }
            """,
            run.Text(Path)
        );
    }

    [Theory]
    [InlineData("void Configure() { app.UseAltinnAppCommonConfiguration(); app.Custom(); }")]
    [InlineData("void Configure() { _ = app.UseAltinnAppCommonConfiguration(); }")]
    [InlineData("void Configure(int value) { app.UseRouting(); }")]
    [InlineData("class Program { void Configure() { app.UseRouting(); } }")]
    public async Task LeavesOtherMethodsAndAnExistingCallWhereItIs(string code)
    {
        var run = await Run(code);
        Assert.Equal(code, run.Text(Path));
        Assert.Empty(run.Findings);
    }
}
