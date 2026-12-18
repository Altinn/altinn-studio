using System.IO;
using System.Text.Json;
using Altinn.App.Api.Extensions;
using Altinn.App.Core.Configuration;
using Altinn.App.Core.Features.Maskinporten.Extensions;
using Altinn.App.Core.Internal;
using Altinn.App.Core.Internal.ProvisionedSecrets;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Configuration.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Xunit.Abstractions;

namespace Altinn.App.Api.Tests.Extensions;

public sealed class WebHostBuilderExtensionsTests
{
    private readonly ITestOutputHelper _outputHelper;

    public WebHostBuilderExtensionsTests(ITestOutputHelper outputHelper) => _outputHelper = outputHelper;

    [Fact]
    public void TryParseEnvironmentJson_ParsesFlatStudioctlEnvironment()
    {
        bool parsed = StudioctlLocalConfiguration.TryParseEnvironmentJson(
            """
            {
              "ASPNETCORE_ENVIRONMENT": "Development",
              "PlatformSettings__ApiStorageEndpoint": "http://local.altinn.cloud:8000/storage/api/v1/",
              "STUDIOCTL_APP_RUN": "1",
              "Ignored": 123
            }
            """,
            out Dictionary<string, string?> values
        );

        Assert.True(parsed);
        Assert.Equal("Development", values["ASPNETCORE_ENVIRONMENT"]);
        Assert.Equal("http://local.altinn.cloud:8000/storage/api/v1/", values["PlatformSettings__ApiStorageEndpoint"]);
        Assert.Equal("1", values["STUDIOCTL_APP_RUN"]);
        Assert.DoesNotContain("Ignored", values.Keys);
    }

    [Fact]
    public void TryParseEnvironmentJson_InvalidJson_ReturnsFalse()
    {
        bool parsed = StudioctlLocalConfiguration.TryParseEnvironmentJson("{", out Dictionary<string, string?> values);

        Assert.False(parsed);
        Assert.Empty(values);
    }

    [Fact]
    public void NormalizeConfigurationKeys_MapsEnvironmentVariableSeparatorsToConfigurationSeparators()
    {
        Dictionary<string, string?> values = new()
        {
            ["PlatformSettings__ApiStorageEndpoint"] = "http://local.altinn.cloud:8000/storage/api/v1/",
            ["OTEL_EXPORTER_OTLP_ENDPOINT"] = "http://otel.local.altinn.cloud:4317",
        };

        Dictionary<string, string?> normalized = StudioctlLocalConfiguration.NormalizeConfigurationKeys(values);

        Assert.Equal(
            "http://local.altinn.cloud:8000/storage/api/v1/",
            normalized["PlatformSettings:ApiStorageEndpoint"]
        );
        Assert.Equal("http://otel.local.altinn.cloud:4317", normalized["OTEL_EXPORTER_OTLP_ENDPOINT"]);
    }

    [Fact]
    public void CreateStartInfo_UsesStudioctlAppEnvWithTheLibrariesRuntimeVersionAndDefaultRandomHostPort()
    {
        var startInfo = StudioctlLocalConfiguration.CreateStartInfo("/apps/test/App/App.csproj");

        Assert.Equal("studioctl", startInfo.FileName);
        Assert.Equal(
            new[] { "app", "env", "--json", "--runtime-version", "9", "--project", "/apps/test/App/App.csproj" },
            startInfo.ArgumentList
        );
        Assert.DoesNotContain("--random-host-port=false", startInfo.ArgumentList);
    }

    /// <summary>
    /// The <c>dotnet run</c> path: what <c>studioctl app env --json</c> prints, imported the way
    /// <see cref="StudioctlLocalConfiguration"/> imports it, is all the provisioned secrets channel needs:
    /// studioctl says where the runtime directory is, as the runtime does for a deployed app. The key is spelled out
    /// because it is the wire contract with studioctl.
    /// </summary>
    [Fact]
    public void ImportedStudioctlEnvironment_ReachesTheProvisionedSecretsChannel()
    {
        using var tempDirectory = new TempDirectory(_outputHelper);
        RuntimeDirectoryTestEnvironment.Create(tempDirectory.Path);
        bool parsed = StudioctlLocalConfiguration.TryParseEnvironmentJson(
            $$"""
            {
              "GeneralSettings__HostName": "local.altinn.cloud",
              "STUDIOCTL_APP_RUN": "1",
              "ALTINN_RUNTIME_DIRECTORY": {{JsonSerializer.Serialize(tempDirectory.Path)}}
            }
            """,
            out Dictionary<string, string?> values
        );
        Assert.True(parsed);
        IConfiguration configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(StudioctlLocalConfiguration.NormalizeConfigurationKeys(values))
            .Build();

        var services = new ServiceCollection();
        services.AddSingleton(configuration);
        services.AddRuntimeEnvironment();
        // The Maskinporten startup check logs, and a container built without a host has no logging of its own.
        services.AddLogging();
        services.Configure<GeneralSettings>(configuration.GetSection("GeneralSettings"));
        services.Configure<PlatformSettings>(settings => TestRuntimeConfiguration.Fill(settings));
        services.AddMaskinportenSettings();
        using ServiceProvider serviceProvider = services.BuildStrictServiceProvider();

        var secrets = serviceProvider.GetRequiredService<ProvisionedSecrets>();
        Assert.Equal(
            Path.GetFullPath(Path.Join(tempDirectory.Path, "provisioned-secrets", "maskinporten-settings.json")),
            secrets.PathOf(ProvisionedSecretFiles.Maskinporten)
        );
    }

    [Fact]
    public void ShouldAdd_StudioctlAppRunSet_ReturnsFalse()
    {
        using var tempDirectory = new TempDirectory(_outputHelper);
        using var environmentVariable = new EnvironmentVariableScope("STUDIOCTL_APP_RUN", "1");

        bool shouldAdd = StudioctlLocalConfiguration.ShouldAdd(
            new TestHostEnvironment(Environments.Development) { ContentRootPath = tempDirectory.Path }
        );

        Assert.False(shouldAdd);
    }

    [Fact]
    public void ShouldAdd_NonDevelopment_ReturnsFalse()
    {
        using var tempDirectory = new TempDirectory(_outputHelper);
        using var environmentVariable = new EnvironmentVariableScope("STUDIOCTL_APP_RUN", null);

        bool shouldAdd = StudioctlLocalConfiguration.ShouldAdd(
            new TestHostEnvironment(Environments.Production) { ContentRootPath = tempDirectory.Path }
        );

        Assert.False(shouldAdd);
    }

    private sealed class TestHostEnvironment(string environmentName) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = environmentName;

        public string ApplicationName { get; set; } = nameof(WebHostBuilderExtensionsTests);

        public string ContentRootPath { get; set; } = AppContext.BaseDirectory;

        public IFileProvider ContentRootFileProvider { get; set; } = new PhysicalFileProvider(AppContext.BaseDirectory);
    }

    private static void AssertUsesPollingFileProvider(JsonConfigurationSource source)
    {
        var fileProvider = Assert.IsType<PhysicalFileProvider>(source.FileProvider);
        Assert.True(source.Optional);
        Assert.True(source.ReloadOnChange);
        Assert.True(fileProvider.UsePollingFileWatcher);
        Assert.True(fileProvider.UseActivePolling);
    }

    private static string CreateRuntimeSettingsJson(string value) =>
        $$"""
            {
              "RuntimeSettings": {
                "Value": "{{value}}"
              }
            }
            """;

    private readonly struct TempDirectory : IDisposable
    {
        private readonly ITestOutputHelper _outputHelper;

        public TempDirectory(ITestOutputHelper outputHelper)
        {
            _outputHelper = outputHelper;
            Path = Directory.CreateTempSubdirectory().FullName;
        }

        public string Path { get; }

        public void Dispose()
        {
            if (!Directory.Exists(Path))
                return;

            try
            {
                Directory.Delete(Path, recursive: true);
            }
            catch (Exception ex)
            {
                _outputHelper.WriteLine(
                    $"WARNING: Failed to clean up temp directory '{Path}': {ex.GetType().Name}: {ex.Message}"
                );
            }
        }
    }

    private sealed class EnvironmentVariableScope : IDisposable
    {
        private readonly string _name;
        private readonly string? _originalValue;

        public EnvironmentVariableScope(string name, string? value)
        {
            _name = name;
            _originalValue = Environment.GetEnvironmentVariable(name);
            Environment.SetEnvironmentVariable(name, value);
        }

        public void Dispose() => Environment.SetEnvironmentVariable(_name, _originalValue);
    }
}
