using Altinn.Studio.Cli.Upgrade;

namespace Studioctl.Tests.Upgrade.v8Tov9;

public sealed class AppSettingsRemovedKeysDetectorTests : IDisposable
{
    private readonly TempAppFolder _app = new();

    public void Dispose() => _app.Dispose();

    private Task<MigrationResult> Migrate() => AppSettingsMigrationTests.Apply(_app);

    [Fact]
    public async Task Reports_removed_keys_and_marks_values_that_are_not_the_default()
    {
        _app.Write(
            "appsettings.json",
            """
            {
              "AppSettings": {
                "AppBasePath": "",
                "OptionsFolder": "options/",
                "UiFolder": "layouts/",
                "AppOidcProvider": "altinn"
              }
            }
            """
        );
        _app.Write(
            "appsettings.Development.json",
            """
            { "appSettings": { "ConfigurationFolder": "config" } }
            """
        );

        var result = await Migrate();

        Assert.False(result.RequiresManualFollowUp);
        Assert.Equal(
            [
                "appsettings.Development.json: AppSettings:ConfigurationFolder",
                "appsettings.json: AppSettings:AppBasePath",
                "appsettings.json: AppSettings:OptionsFolder",
                "appsettings.json: AppSettings:UiFolder = \"layouts/\" (not the default 'ui/' - check where the app's files are)",
            ],
            result.Warnings.Where(w => w.Contains("appsettings", StringComparison.Ordinal))
        );
    }

    [Fact]
    public async Task Is_quiet_without_removed_keys()
    {
        _app.Write("appsettings.json", """{ "AppSettings": { "AppOidcProvider": "altinn" } }""");

        Assert.Empty((await Migrate()).Findings);
    }

    [Fact]
    public async Task Reports_unreadable_json()
    {
        _app.Write("appsettings.json", """{ "AppSettings": { "AppOidcProvider": "altinn" } }""");
        _app.Write("appsettings.Staging.json", "not json");

        Assert.Equal(["settings.unreadable"], (await Migrate()).Findings.Select(f => f.Code));
    }
}
