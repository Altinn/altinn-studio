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

    /// <summary>
    /// Readiness holds the codes to the rule the startup check holds them to. Codes the platform writes after the app
    /// has started, and that the app cannot use, keep it not ready, and codes it can use turn it ready, without a
    /// restart.
    /// </summary>
    [Fact]
    public async Task NotReady_WhileDeployedCodesCannotBeUsed_ReadyOnceTheyCan()
    {
        RuntimeDirectoryTestEnvironment.WriteMaskinportenClient(_runtimeDirectory);
        await using ServiceProvider services = Build(_platformHostName);
        await Check(services).StartAsync(CancellationToken.None);
        var wait = services.GetRequiredService<ProvisionedSecretsWait>();
        Assert.Contains(
            "waits for the platform to provision app-codes.json",
            wait.WhyNotReady(),
            StringComparison.Ordinal
        );

        await File.WriteAllTextAsync(AppCodesPath(), """{ "AppCodes": { "WorkflowEngineCallback": [] } }""");
        string? whyNotReady = await Until(
            wait,
            why => why?.Contains("cannot use app-codes.json", StringComparison.Ordinal) == true
        );
        Assert.Contains("WorkflowEngineCallback is not configured", whyNotReady, StringComparison.Ordinal);
        Assert.DoesNotContain("waits for", whyNotReady, StringComparison.Ordinal);

        RuntimeDirectoryTestEnvironment.WriteAppCodes(_runtimeDirectory);
        Assert.Null(await Until(wait, why => why is null));
    }

    /// <summary>
    /// Readiness leaves out expiry: codes that expire while the app runs fail the workflow engine's callbacks, but
    /// keep the app in traffic.
    /// </summary>
    [Fact]
    public async Task Ready_WhenEveryDeployedCodeHasExpired()
    {
        RuntimeDirectoryTestEnvironment.WriteMaskinportenClient(_runtimeDirectory);
        DateTimeOffset expiredAt = DateTimeOffset.UnixEpoch;
        await File.WriteAllTextAsync(AppCodesPath(), AppCodesExpiringAt(expiredAt));
        await using ServiceProvider services = Build(_platformHostName);

        Assert.Null(services.GetRequiredService<ProvisionedSecretsWait>().WhyNotReady());

        // A local run is always ready, so the answer only counts for a deployed app that holds the expired code.
        Assert.False(services.GetRequiredService<RuntimeEnvironment>().IsLocaltestPlatform());
        AppCodesSettings held = services.GetRequiredService<IOptionsMonitor<AppCodesSettings>>().CurrentValue;
        Assert.Equal(expiredAt, Assert.Single(held.WorkflowEngineCallback).ExpiresAt);
    }

    /// <summary>
    /// Codes that have all expired when the app starts stop the host, deployed or local, as codes the app cannot use
    /// do.
    /// </summary>
    [Theory]
    [InlineData(_platformHostName)]
    [InlineData(_localtestHostName)]
    public async Task DoesNotStart_WithOnlyExpiredCodes(string hostName)
    {
        RuntimeDirectoryTestEnvironment.WriteMaskinportenClient(_runtimeDirectory);
        await File.WriteAllTextAsync(AppCodesPath(), AppCodesExpiringAt(DateTimeOffset.UtcNow.AddDays(-1)));
        await using ServiceProvider services = Build(hostName);

        var exception = await Assert.ThrowsAsync<OptionsValidationException>(() =>
            Check(services).StartAsync(CancellationToken.None)
        );
        Assert.Contains("only expired codes", exception.Message, StringComparison.Ordinal);
    }

    /// <summary>
    /// A local run is never kept from being ready by the codes: it does not start without codes it can use.
    /// </summary>
    [Fact]
    public async Task Ready_InALocalRun()
    {
        await using ServiceProvider services = Build(_localtestHostName);

        Assert.Null(services.GetRequiredService<ProvisionedSecretsWait>().WhyNotReady());
    }

    /// <summary>
    /// Asks <paramref name="wait"/> why the app is not ready until the answer meets <paramref name="done"/>. The
    /// libraries poll the files, so a change reaches the app within seconds rather than at once.
    /// </summary>
    private static async Task<string?> Until(ProvisionedSecretsWait wait, Func<string?, bool> done)
    {
        string? whyNotReady = wait.WhyNotReady();
        for (var deadline = DateTime.UtcNow.AddSeconds(30); !done(whyNotReady) && DateTime.UtcNow < deadline; )
        {
            await Task.Delay(100);
            whyNotReady = wait.WhyNotReady();
        }

        Assert.True(done(whyNotReady), whyNotReady);
        return whyNotReady;
    }

    private static string AppCodesExpiringAt(DateTimeOffset expiresAt) =>
        $$"""
            {
              "AppCodes": {
                "WorkflowEngineCallback": [
                  { "Id": "expired", "Code": "a-code-that-is-long-enough-to-sign-with", "ExpiresAt": "{{expiresAt:O}}" }
                ]
              }
            }
            """;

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
