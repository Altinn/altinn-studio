using Altinn.Studio.Cli.Upgrade.v8Tov9;
using Altinn.Studio.Cli.Upgrade.v8Tov9.CSharpApiMigration;

namespace Studioctl.Tests.Upgrade.v8Tov9;

/// <summary>
/// Covers <see cref="AppConfigurationCallMigration"/>: the app's <c>LoadAppConfig()</c> and its own
/// <c>AddUserSecrets&lt;T&gt;()</c> go, with what they leave empty.
/// </summary>
public sealed class AppConfigurationCallMigrationTests : IDisposable
{
    private readonly TempAppFolder _app = new();

    public void Dispose() => _app.Dispose();

    private MigrationResult Migrate() =>
        new AppConfigurationCallMigration(new CSharpSourceScanner(Path.Combine(_app.Root, "App"))).Migrate();

    [Fact]
    public void Removes_the_calls_and_what_they_leave_empty()
    {
        _app.Write(
            "Program.cs",
            """
            WebApplicationBuilder builder = WebApplication.CreateBuilder(args);
            builder.WebHost.ConfigureAppWebHost(args);

            if (!builder.Environment.IsDevelopment())
                builder.AddAzureKeyVaultAsConfigProvider();
            else
                builder.Configuration.AddUserSecrets<Program>();

            if (builder.Environment.IsDevelopment())
            {
                builder.Configuration.AddUserSecrets<Program>();
            }

            builder.WebHost.ConfigureAppConfiguration((_, config) =>
            {
                config.LoadAppConfig(args);
                ConnectToKeyVault(config);
            });
            builder.WebHost.ConfigureAppConfiguration((_, config) =>
            {
                config.LoadAppConfig(args);
            });
            builder.Configuration.AddUserSecrets<Library.Settings>();
            """
        );

        var result = Migrate();

        Assert.Equal(4, result.Messages.Count);
        Assert.All(result.Messages, message => Assert.Contains("Program.cs:", message.Text, StringComparison.Ordinal));
        Assert.Equal(
            """
            WebApplicationBuilder builder = WebApplication.CreateBuilder(args);
            builder.WebHost.ConfigureAppWebHost(args);

            if (!builder.Environment.IsDevelopment())
                builder.AddAzureKeyVaultAsConfigProvider();

            builder.WebHost.ConfigureAppConfiguration((_, config) =>
            {
                ConnectToKeyVault(config);
            });
            builder.Configuration.AddUserSecrets<Library.Settings>();
            """,
            _app.Read("Program.cs")
        );
    }

    [Fact]
    public void Leaves_an_app_without_the_calls_alone()
    {
        const string source = """
            WebApplicationBuilder builder = WebApplication.CreateBuilder(args);
            builder.WebHost.ConfigureAppWebHost(args);
            """;
        _app.Write("Program.cs", source);

        var result = Migrate();

        Assert.Empty(result.Messages);
        Assert.Equal(source, _app.Read("Program.cs"));
    }
}
