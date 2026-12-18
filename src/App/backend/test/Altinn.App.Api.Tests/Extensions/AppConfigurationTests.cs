using Altinn.App.Api.Extensions;
using Altinn.App.Core.Internal.App;
using Altinn.App.Core.Internal.Runtime;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;

namespace Altinn.App.Api.Tests.Extensions;

public sealed class AppConfigurationTests : IDisposable
{
    private readonly string _contentRoot = Directory.CreateTempSubdirectory("altinn-app-content-root-").FullName;
    private readonly string _runtimeDirectory = RuntimeDirectoryTestEnvironment.Create(
        Directory.CreateTempSubdirectory("altinn-app-runtime-").FullName
    );

    [Fact]
    public void Each_Layer_Overrides_The_Ones_Below_It()
    {
        WriteJson(_contentRoot, "appsettings.json", "app-settings", "A", "B", "C", "D", "E");
        WriteJson(_contentRoot, "appsettings.Development.json", "development", "A", "B", "C", "D", "E");
        WriteJson(_contentRoot, "appsettings.Local.json", "local", "A", "B", "C", "D");
        WriteJson(Runtime.AppSecrets, "secrets.json", "app-secrets", "A", "B");
        WriteJson(Runtime.RuntimeConfiguration, "10-common.json", "runtime-common", "A");
        WriteJson(Runtime.RuntimeConfiguration, "20-environment.json", "runtime-environment", "A");
        WebApplicationBuilder builder = CreateBuilder(
            "Development",
            "--Layer:A=command-line",
            "--Layer:B=command-line",
            "--Layer:C=command-line"
        );

        AppConfiguration.Add(builder.Configuration, builder.Environment);

        Assert.Equal(
            new Dictionary<string, string?>
            {
                ["A"] = "runtime-environment",
                ["B"] = "app-secrets",
                ["C"] = "command-line",
                ["D"] = "local",
                ["E"] = "development",
            },
            new[] { "A", "B", "C", "D", "E" }.ToDictionary(key => key, key => builder.Configuration[$"Layer:{key}"])
        );
    }

    // The platform provisions a service, such as a database, as a JSON file of its own in the provisioned secrets, which
    // the app reads above its secrets and below runtime configuration. The files the libraries host there are read
    // through ProvisionedSecrets, and never reach the app's configuration.
    [Fact]
    public void Every_Provisioned_Service_Is_Configuration_And_No_Hosted_File_Is()
    {
        WriteJson(Runtime.AppSecrets, "secrets.json", "app-secrets", "A", "B", "C");
        WriteJson(Runtime.RuntimeConfiguration, "10-common.json", "runtime-common", "A");
        File.WriteAllText(
            Path.Join(Runtime.ProvisionedSecrets, "postgresql.json"),
            """{"PostgreSQL":{"ConnectionString":"Host=made-up;Database=example-app"}}"""
        );
        File.WriteAllText(
            Path.Join(Runtime.ProvisionedSecrets, "made-up-cache.json"),
            """{"MadeUpCache":{"Endpoint":"made-up-cache:6379"}}"""
        );
        WriteJson(Runtime.ProvisionedSecrets, "made-up-service.json", "provisioned-service", "A", "B");
        RuntimeDirectoryTestEnvironment.WriteMaskinportenClient(_runtimeDirectory);
        RuntimeDirectoryTestEnvironment.WriteAppCodes(_runtimeDirectory);
        WebApplicationBuilder builder = CreateBuilder("Production");

        AppConfiguration.Add(builder.Configuration, builder.Environment);

        Assert.Equal("Host=made-up;Database=example-app", builder.Configuration["PostgreSQL:ConnectionString"]);
        Assert.Equal("made-up-cache:6379", builder.Configuration["MadeUpCache:Endpoint"]);
        Assert.Equal(
            new Dictionary<string, string?>
            {
                ["A"] = "runtime-common",
                ["B"] = "provisioned-service",
                ["C"] = "app-secrets",
            },
            new[] { "A", "B", "C" }.ToDictionary(key => key, key => builder.Configuration[$"Layer:{key}"])
        );
        foreach (var hosted in Core.Internal.ProvisionedSecrets.ProvisionedSecretFiles.All)
        {
            Assert.True(File.Exists(Path.Join(Runtime.ProvisionedSecrets, hosted.FileName)));
            Assert.False(builder.Configuration.GetSection(hosted.SectionName).Exists(), hosted.SectionName);
        }
    }

    [Fact]
    public void Local_Settings_Are_Read_Only_In_Development()
    {
        WriteJson(_contentRoot, "appsettings.json", "app-settings", "A");
        WriteJson(_contentRoot, "appsettings.Local.json", "local", "A");
        WebApplicationBuilder builder = CreateBuilder("Production");

        AppConfiguration.Add(builder.Configuration, builder.Environment);

        Assert.Equal("app-settings", builder.Configuration["Layer:A"]);
    }

    [Fact]
    public void Calling_It_Again_Adds_Nothing()
    {
        WebApplicationBuilder builder = CreateBuilder("Development");

        AppConfiguration.Add(builder.Configuration, builder.Environment);
        int count = builder.Configuration.Sources.Count;
        AppConfiguration.Add(builder.Configuration, builder.Environment);

        Assert.Equal(count, builder.Configuration.Sources.Count);
    }

    [Theory]
    [InlineData(null, "ALTINN_RUNTIME_DIRECTORY is not set")]
    [InlineData("missing", "does not exist")]
    [InlineData("without-subdirectories", "does not exist")]
    public void The_App_Refuses_To_Start_Without_A_Runtime_Directory(string? directory, string reason)
    {
        if (directory == "without-subdirectories")
        {
            Directory.CreateDirectory(Path.Join(_contentRoot, directory));
        }
        WebApplicationBuilder builder = WebApplication.CreateBuilder(
            new WebApplicationOptions { ContentRootPath = _contentRoot, EnvironmentName = "Production" }
        );
        builder.Configuration[RuntimeDirectory.VariableName] = directory is null
            ? null
            : Path.Join(_contentRoot, directory);

        var exception = Assert.Throws<ApplicationConfigException>(() =>
            AppConfiguration.Add(builder.Configuration, builder.Environment)
        );

        Assert.Contains(reason, exception.Message, StringComparison.Ordinal);
        Assert.Contains("released without a runtime version", exception.Message, StringComparison.Ordinal);
        Assert.Contains("'studioctl app run --runtime-version 9'", exception.Message, StringComparison.Ordinal);
        Assert.Contains("'studioctl app env --runtime-version 9'", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_Startup_Check_Refuses_A_Source_Added_After_Runtime_Configuration()
    {
        WebApplicationBuilder builder = CreateBuilder("Development");
        AppConfiguration.Add(builder.Configuration, builder.Environment);
        builder.Configuration.AddInMemoryCollection([new("PlatformSettings:ApiStorageEndpoint", "https://elsewhere/")]);
        var check = new AppConfigurationCheck(builder.Configuration, NullLogger<AppConfigurationCheck>.Instance);

        var exception = await Assert.ThrowsAsync<ApplicationConfigException>(() =>
            check.StartAsync(CancellationToken.None)
        );

        Assert.Contains("MemoryConfigurationProvider", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_Startup_Check_Accepts_The_Libraries_Sources_Last()
    {
        WebApplicationBuilder builder = CreateBuilder("Development");
        AppConfiguration.Add(builder.Configuration, builder.Environment);
        var check = new AppConfigurationCheck(builder.Configuration, NullLogger<AppConfigurationCheck>.Instance);

        await check.StartAsync(CancellationToken.None);
    }

    [Fact]
    public async Task A_Changed_File_That_Cannot_Be_Read_Keeps_The_Last_Values()
    {
        // Each write gets a time of its own, since writes within the file system's clock tick share one, and the
        // polling watcher sees a change by the time.
        string file = Path.Join(Runtime.RuntimeConfiguration, "20-environment.json");
        File.WriteAllText(file, """{ "Layer": { "A": "before" } }""");
        File.SetLastWriteTimeUtc(file, KubernetesProjectedVolume.InitialVersionLastWriteTimeUtc);
        IConfigurationRoot configuration = new ConfigurationBuilder()
            .Add(new RuntimeFilesConfigurationSource(Runtime.RuntimeConfiguration, RuntimeLayer.RuntimeConfiguration))
            .Build();
        using var disposable = configuration as IDisposable;
        var provider = configuration.Providers.OfType<RuntimeFilesConfigurationProvider>().Single();
        var failed = new TaskCompletionSource<Exception>(TaskCreationOptions.RunContinuationsAsynchronously);
        provider.ReloadFailed += (_, exception) => failed.TrySetResult(exception);

        File.WriteAllText(file, """{ "Layer": { "A": """);
        File.SetLastWriteTimeUtc(file, KubernetesProjectedVolume.UpdatedVersionLastWriteTimeUtc);
        await failed.Task.WaitAsync(TimeSpan.FromSeconds(30));
        Assert.Equal("before", configuration["Layer:A"]);

        File.WriteAllText(file, """{ "Layer": { "A": "after" } }""");
        File.SetLastWriteTimeUtc(file, KubernetesProjectedVolume.UpdatedVersionLastWriteTimeUtc.AddSeconds(10));
        await Wait.Until(() => configuration["Layer:A"] == "after", TimeSpan.FromSeconds(30));
    }

    [LinuxOnlyFact]
    public async Task A_File_Reloads_When_The_Kubernetes_Data_Symlink_Changes()
    {
        const string fileName = "20-environment.json";
        var projectedVolume = new KubernetesProjectedVolume(Runtime.RuntimeConfiguration);
        projectedVolume.WriteVersion(
            KubernetesProjectedVolume.InitialVersionDirectoryName,
            fileName,
            """{ "Layer": { "A": "before" } }""",
            KubernetesProjectedVolume.InitialVersionLastWriteTimeUtc
        );
        projectedVolume.CreateSymlinks(KubernetesProjectedVolume.InitialVersionDirectoryName, fileName);
        IConfigurationRoot configuration = new ConfigurationBuilder()
            .Add(new RuntimeFilesConfigurationSource(Runtime.RuntimeConfiguration, RuntimeLayer.RuntimeConfiguration))
            .Build();
        using var disposable = configuration as IDisposable;
        Assert.Equal("before", configuration["Layer:A"]);

        projectedVolume.WriteVersion(
            KubernetesProjectedVolume.UpdatedVersionDirectoryName,
            fileName,
            """{ "Layer": { "A": "after" } }""",
            KubernetesProjectedVolume.UpdatedVersionLastWriteTimeUtc
        );
        projectedVolume.SwapDataSymlink(KubernetesProjectedVolume.UpdatedVersionDirectoryName);

        await Wait.Until(() => configuration["Layer:A"] == "after", TimeSpan.FromSeconds(30));
    }

    private RuntimeDirectory Runtime => new(_runtimeDirectory);

    private WebApplicationBuilder CreateBuilder(string environment, params string[] args)
    {
        WebApplicationBuilder builder = WebApplication.CreateBuilder(
            new WebApplicationOptions
            {
                ContentRootPath = _contentRoot,
                EnvironmentName = environment,
                Args = args,
            }
        );
        builder.Configuration[RuntimeDirectory.VariableName] = _runtimeDirectory;
        return builder;
    }

    private static void WriteJson(string directory, string fileName, string value, params string[] keys) =>
        File.WriteAllText(
            Path.Join(directory, fileName),
            System.Text.Json.JsonSerializer.Serialize(
                new Dictionary<string, Dictionary<string, string>>
                {
                    ["Layer"] = keys.ToDictionary(key => key, _ => value),
                }
            )
        );

    public void Dispose()
    {
        Directory.Delete(_contentRoot, recursive: true);
        Directory.Delete(_runtimeDirectory, recursive: true);
    }
}
