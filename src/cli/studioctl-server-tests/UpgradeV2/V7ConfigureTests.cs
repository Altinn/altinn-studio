using Altinn.Studio.Cli.UpgradeV2;
using Altinn.Studio.Cli.UpgradeV2.V7ToV8;
using Altinn.Studio.Common.AppTesting;

namespace Studioctl.Tests.UpgradeV2;

public sealed class V7ConfigureTests
{
    private const string Path = "App/Program.cs";

    private static Task<UpgradeRun> Run(string code) =>
        UpgradeRun.Of(
            UpgradeRun.Snapshot(TestApp.Empty().WithFile(Path, code)).Given(V7Project.Value, null),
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
