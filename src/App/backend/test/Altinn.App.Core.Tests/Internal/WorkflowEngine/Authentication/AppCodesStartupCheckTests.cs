using Altinn.App.Core.Configuration;
using Altinn.App.Core.Infrastructure.Clients.Secrets;
using Altinn.App.Core.Internal;
using Altinn.App.Core.Internal.ProvisionedSecrets;
using Altinn.App.Core.Internal.WorkflowEngine.Authentication;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;

namespace Altinn.App.Core.Tests.Internal.WorkflowEngine.Authentication;

/// <summary>
/// When the app's callback verification codes stop the host, and when a deployed app waits for them instead.
/// </summary>
public sealed class AppCodesStartupCheckTests : IDisposable
{
    private const string _platformHostName = "at22.altinn.cloud";
    private const string _localtestHostName = "local.altinn.cloud";

    private readonly string _runtimeDirectory = RuntimeDirectoryTestEnvironment.Create(
        Directory.CreateTempSubdirectory("altinn-app-codes-").FullName
    );

    public void Dispose() => Directory.Delete(_runtimeDirectory, recursive: true);

    /// <summary>
    /// The platform can write the codes after a deployed app has started, so the app starts without them, and is not
    /// ready until they are there.
    /// </summary>
    [Fact]
    public async Task Starts_AndWaits_WhenDeployedWithoutCodes()
    {
        await using ServiceProvider services = Build(_platformHostName);

        await Check(services).StartAsync(CancellationToken.None);

        Assert.Contains(
            ProvisionedSecretFiles.AppCodes,
            services.GetRequiredService<ProvisionedSecretsWait>().Missing()
        );
    }

    [Fact]
    public async Task DoesNotStart_WhenDeployedWithCodesItCannotUse()
    {
        await File.WriteAllTextAsync(AppCodesPath(), """{ "AppCodes": { "WorkflowEngineCallback": [] } }""");
        await using ServiceProvider services = Build(_platformHostName);

        var exception = await Assert.ThrowsAsync<OptionsValidationException>(() =>
            Check(services).StartAsync(CancellationToken.None)
        );
        Assert.Contains("WorkflowEngineCallback is not configured", exception.Message, StringComparison.Ordinal);
    }

    /// <summary>
    /// studioctl writes the codes before it starts a local run, so a local run without them does not start.
    /// </summary>
    [Fact]
    public async Task DoesNotStart_InALocalRunWithoutCodes()
    {
        await using ServiceProvider services = Build(_localtestHostName);

        await Assert.ThrowsAsync<OptionsValidationException>(() => Check(services).StartAsync(CancellationToken.None));
        Assert.Empty(services.GetRequiredService<ProvisionedSecretsWait>().Missing());
    }

    [Theory]
    [InlineData(_platformHostName)]
    [InlineData(_localtestHostName)]
    public async Task Starts_WithUsableCodes(string hostName)
    {
        RuntimeDirectoryTestEnvironment.WriteAppCodes(_runtimeDirectory);
        await using ServiceProvider services = Build(hostName);

        await Check(services).StartAsync(CancellationToken.None);

        Assert.DoesNotContain(
            ProvisionedSecretFiles.AppCodes,
            services.GetRequiredService<ProvisionedSecretsWait>().Missing()
        );
    }

    private string AppCodesPath() =>
        Path.Join(
            RuntimeDirectoryTestEnvironment.ProvisionedSecretsOf(_runtimeDirectory),
            ProvisionedSecretFiles.AppCodes.FileName
        );

    private static AppCodesStartupCheck Check(IServiceProvider services) =>
        ActivatorUtilities.CreateInstance<AppCodesStartupCheck>(services);

    private ServiceProvider Build(string hostName)
    {
        var services = new ServiceCollection();
        services.AddSingleton<IConfiguration>(
            new ConfigurationBuilder()
                .AddInMemoryCollection(RuntimeDirectoryTestEnvironment.VariablesFor(_runtimeDirectory))
                .Build()
        );
        services.AddLogging();
        services.AddRuntimeEnvironment();
        services.Configure<GeneralSettings>(options => options.HostName = hostName);
        services.Configure<PlatformSettings>(settings => TestRuntimeConfiguration.Fill(settings));
        services.BindProvisionedSecret<AppCodesSettings>(ProvisionedSecretFiles.AppCodes);
        services.TryAddEnumerable(
            ServiceDescriptor.Singleton<IValidateOptions<AppCodesSettings>, WorkflowCallbackAppCodesValidator>()
        );
        return services.BuildServiceProvider();
    }
}
