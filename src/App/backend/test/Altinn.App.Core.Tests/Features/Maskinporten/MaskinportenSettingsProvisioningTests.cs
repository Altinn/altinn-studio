using Altinn.App.Core.Configuration;
using Altinn.App.Core.Features.Maskinporten.Extensions;
using Altinn.App.Core.Features.Maskinporten.Models;
using Altinn.App.Core.Internal;
using Altinn.App.Core.Internal.ProvisionedSecrets;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Testing;
using Microsoft.Extensions.Options;

namespace Altinn.App.Core.Tests.Features.Maskinporten;

/// <summary>
/// Maskinporten as a tenant of the provisioned secrets channel: what an app's
/// <see cref="MaskinportenSettings"/> bind to, and what they refuse to bind to.
/// </summary>
public sealed class MaskinportenSettingsProvisioningTests
{
    private const string _fileName = "maskinporten-settings.json";
    private const string _platformHostName = "at22.altinn.cloud";
    private const string _localtestHostName = "local.altinn.cloud";

    private static readonly ProvisionedSecretFile _file = ProvisionedSecretFiles.Maskinporten;

    [Fact]
    public async Task Options_BindTheProvisionedFile()
    {
        using var tempDirectory = new TempDirectory();
        await WriteSettings(tempDirectory.Path, "provisioned-client");

        await using var serviceProvider = BuildAppProvider(_platformHostName, tempDirectory.Path);

        var settings = serviceProvider.GetRequiredService<IOptions<MaskinportenSettings>>().Value;
        Assert.Equal("provisioned-client", settings.ClientId);
        Assert.Equal("https://test.maskinporten.no/", settings.Authority);
    }

    [Fact]
    public async Task Options_IgnoreAnyMaskinportenInputInTheAppConfiguration()
    {
        // The whole point of the private channel: an app cannot supply, extend or displace the credentials the
        // platform provisions, no matter what it puts in its own configuration. The v8 keys are spelled out
        // because an upgrading app still has them in its appsettings.json, and they must be inert.
        using var tempDirectory = new TempDirectory();
        await WriteSettings(tempDirectory.Path, "provisioned-client");

        await using var serviceProvider = BuildAppProvider(
            _platformHostName,
            tempDirectory.Path,
            ("MaskinportenSettings:clientId", "app-supplied-client"),
            ("MaskinportenSettings:jwkBase64", "app-supplied-key"),
            ("MaskinportenSettingsFilepath", "/app/an-identity-of-my-own.json"),
            ("AppSettings:RuntimeSecretsDirectory", "/app/secrets-of-my-own")
        );

        var settings = serviceProvider.GetRequiredService<IOptions<MaskinportenSettings>>().Value;
        Assert.Equal("provisioned-client", settings.ClientId);
        Assert.Null(settings.JwkBase64);
    }

    [Fact]
    public async Task Options_FailValidation_WhenNothingIsProvisioned()
    {
        using var tempDirectory = new TempDirectory();

        await using var serviceProvider = BuildAppProvider(_platformHostName, tempDirectory.Path);

        var exception = Assert.Throws<OptionsValidationException>(() =>
            serviceProvider.GetRequiredService<IOptions<MaskinportenSettings>>().Value
        );
        // The failure names the place the platform provisions into, not a field, and points a developer who
        // hits it on their own machine at the tool that provisions locally.
        Assert.Contains(Path.Join(tempDirectory.Path, _fileName), exception.Message, StringComparison.Ordinal);
        Assert.Contains("where the platform provisions them", exception.Message, StringComparison.Ordinal);
        Assert.Contains("studioctl app maskinporten set", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Options_FailValidationFieldByField_WhenTheFileIsIncomplete()
    {
        // A partial file is a different problem from a missing one, and the data annotations describe it.
        using var tempDirectory = new TempDirectory();
        await File.WriteAllTextAsync(
            Path.Join(tempDirectory.Path, _fileName),
            """{ "MaskinportenSettings": { "clientId": "half-a-client" } }"""
        );

        await using var serviceProvider = BuildAppProvider(_platformHostName, tempDirectory.Path);

        var exception = Assert.Throws<OptionsValidationException>(() =>
            serviceProvider.GetRequiredService<IOptions<MaskinportenSettings>>().Value
        );
        Assert.Contains("Authority", exception.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("studioctl", exception.Message, StringComparison.Ordinal);
    }

    /// <summary>
    /// A file holding only the key is still a file the platform provisioned, and the data annotations are what
    /// describe it: they name the fields it is missing. The "nothing is stored" message belongs to the empty
    /// file alone, and would send a developer to store a client they have already stored.
    /// </summary>
    [Fact]
    public async Task Options_FailValidationFieldByField_WhenOnlyTheKeyWasProvisioned()
    {
        using var tempDirectory = new TempDirectory();
        await File.WriteAllTextAsync(
            Path.Join(tempDirectory.Path, _fileName),
            """{ "MaskinportenSettings": { "jwk": { "kty": "RSA", "kid": "a-key-and-nothing-else" } } }"""
        );

        await using var serviceProvider = BuildAppProvider(_localtestHostName, tempDirectory.Path);

        var exception = Assert.Throws<OptionsValidationException>(() =>
            serviceProvider.GetRequiredService<IOptions<MaskinportenSettings>>().Value
        );
        Assert.Contains("Authority", exception.Message, StringComparison.Ordinal);
        Assert.Contains("ClientId", exception.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(
            "No Maskinporten client is stored for this local run",
            exception.Message,
            StringComparison.Ordinal
        );
    }

    /// <summary>
    /// A client the app cannot sign with is refused when the credentials are read, not on the first token request:
    /// the key has to be one the client's own conversion accepts. The message names the field, never the key.
    /// </summary>
    [Theory]
    [InlineData(null, null, "has no private key")]
    [InlineData("""{ "kty": "RSA", "kid": "half-a-key", "d": "private-part" }""", null, "Jwk is not a usable")]
    [InlineData(null, "not-base64-private-part", "JwkBase64 is not a usable")]
    [InlineData(null, "eyJrdHkiOiJSU0EiLCJkIjoicHJpdmF0ZS1wYXJ0In0=", "JwkBase64 is not a usable")]
    public async Task Options_FailValidation_WhenTheClientHasNoUsableKey(string? jwk, string? jwkBase64, string failure)
    {
        using var tempDirectory = new TempDirectory();
        string key =
            (jwk is null ? "" : $", \"jwk\": {jwk}") + (jwkBase64 is null ? "" : $", \"jwkBase64\": \"{jwkBase64}\"");
        await File.WriteAllTextAsync(
            Path.Join(tempDirectory.Path, _fileName),
            $$"""{ "MaskinportenSettings": { "authority": "https://test.maskinporten.no/", "clientId": "keyless-client"{{key}} } }"""
        );

        await using var serviceProvider = BuildAppProvider(_platformHostName, tempDirectory.Path);

        var exception = Assert.Throws<OptionsValidationException>(() =>
            serviceProvider.GetRequiredService<IOptions<MaskinportenSettings>>().Value
        );
        Assert.Contains(failure, exception.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("private-part", exception.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("keyless-client", exception.Message, StringComparison.Ordinal);
    }

    /// <summary>
    /// A client without a usable key stops a deployed app at startup, and a local run starts all the same.
    /// </summary>
    [Theory]
    [InlineData(_platformHostName, false)]
    [InlineData(_localtestHostName, true)]
    public async Task Host_StartsOnlyLocally_WhenTheClientHasNoKey(string hostName, bool starts)
    {
        using var tempDirectory = new TempDirectory();
        await File.WriteAllTextAsync(
            Path.Join(tempDirectory.Path, _fileName),
            """{ "MaskinportenSettings": { "authority": "https://test.maskinporten.no/", "clientId": "keyless-client" } }"""
        );
        using IHost host = BuildAppHost(hostName, tempDirectory.Path);

        if (starts)
        {
            await host.StartAsync();
            await host.StopAsync();
        }
        else
        {
            var exception = await Assert.ThrowsAsync<OptionsValidationException>(() => host.StartAsync());
            Assert.Contains("has no private key", exception.Message, StringComparison.Ordinal);
        }
    }

    /// <summary>
    /// Operator key rotation reaches a running app: the channel polls, and the change token it publishes is
    /// what <see cref="IOptionsMonitor{TOptions}"/> rebinds on.
    /// </summary>
    [Fact]
    public async Task Options_Reload_WhenTheProvisionedFileIsRotated()
    {
        using var tempDirectory = new TempDirectory();
        await WriteSettings(tempDirectory.Path, "client-before");

        await using var serviceProvider = BuildAppProvider(_platformHostName, tempDirectory.Path);
        var options = serviceProvider.GetRequiredService<IOptionsMonitor<MaskinportenSettings>>();
        Assert.Equal("client-before", options.CurrentValue.ClientId);

        await WriteSettings(tempDirectory.Path, "client-after", DateTime.UtcNow.AddMinutes(1));

        await Wait.Until(() => TryReadClientId(options) == "client-after", TimeSpan.FromSeconds(30));
    }

    /// <summary>
    /// A MaskinportenSettings section in the app's own configuration is not a Maskinporten surface anywhere,
    /// localtest included: the provisioned file is the only input, so there is never a section name to get right.
    /// </summary>
    [Fact]
    public async Task Options_IgnoreAMaskinportenSection_OnLocaltest()
    {
        using var tempDirectory = new TempDirectory();

        await using var serviceProvider = BuildAppProvider(
            _localtestHostName,
            tempDirectory.Path,
            ("MaskinportenSettings:authority", "https://test.maskinporten.no/"),
            ("MaskinportenSettings:clientId", "developers-own-client")
        );

        Assert.Throws<OptionsValidationException>(() =>
            serviceProvider.GetRequiredService<IOptions<MaskinportenSettings>>().Value
        );
    }

    /// <summary>
    /// The platform provisioned a directory but no client - the state a developer is in before they have
    /// stored one. On localtest the failure says exactly what to run, and not where: where studioctl keeps
    /// the client is studioctl's business, and naming it would invite hand edits.
    /// </summary>
    [Fact]
    public async Task Options_NameTheStudioctlCommand_WhenNothingIsStoredLocally()
    {
        using var tempDirectory = new TempDirectory();

        await using var serviceProvider = BuildAppProvider(_localtestHostName, tempDirectory.Path);

        var exception = Assert.Throws<OptionsValidationException>(() =>
            serviceProvider.GetRequiredService<IOptions<MaskinportenSettings>>().Value
        );
        Assert.Contains(
            "No Maskinporten client is stored for this local run",
            exception.Message,
            StringComparison.Ordinal
        );
        Assert.Contains("studioctl app maskinporten set", exception.Message, StringComparison.Ordinal);
        Assert.Contains("without a restart", exception.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(tempDirectory.Path, exception.Message, StringComparison.Ordinal);
    }

    /// <summary>
    /// The platform can write the client after a deployed app has started, so the app starts without one, says what
    /// it waits for, and is not ready until the file is there.
    /// </summary>
    [Fact]
    public async Task Host_Starts_WhenNothingIsProvisionedOnThePlatformYet()
    {
        using var tempDirectory = new TempDirectory();
        using IHost host = BuildAppHost(_platformHostName, tempDirectory.Path);

        await host.StartAsync();
        await host.StopAsync();

        FakeLogRecord startupLine = Assert.Single(
            host.Services.GetFakeLogCollector().GetSnapshot(),
            log => log.Level == LogLevel.Information && log.Message.Contains(_fileName, StringComparison.Ordinal)
        );
        Assert.Contains(tempDirectory.Path, startupLine.Message, StringComparison.Ordinal);
        Assert.Contains("is not ready until it has", startupLine.Message, StringComparison.Ordinal);
        Assert.Equal(
            [_file],
            host.Services.GetRequiredService<ProvisionedSecretsWait>().Missing().Where(file => file == _file)
        );
    }

    /// <summary>
    /// Studio provisions every app's Maskinporten client, so a deployed app with an incomplete one does not start:
    /// that is a deployment an operator has to see, not a token request that fails hours in.
    /// </summary>
    [Fact]
    public async Task Host_DoesNotStart_WhenTheProvisionedClientIsIncompleteOnThePlatform()
    {
        using var tempDirectory = new TempDirectory();
        await File.WriteAllTextAsync(Path.Join(tempDirectory.Path, _fileName), "{}");
        using IHost host = BuildAppHost(_platformHostName, tempDirectory.Path);

        var exception = await Assert.ThrowsAsync<OptionsValidationException>(() => host.StartAsync());

        Assert.Contains(Path.Join(tempDirectory.Path, _fileName), exception.Message, StringComparison.Ordinal);
        Assert.Contains("where the platform provisions them", exception.Message, StringComparison.Ordinal);
    }

    /// <summary>
    /// A local run waits for nothing: what it lacks, the developer stores.
    /// </summary>
    [Fact]
    public async Task Wait_IsForNothing_InALocalRun()
    {
        using var tempDirectory = new TempDirectory();
        await using var serviceProvider = BuildAppProvider(_localtestHostName, tempDirectory.Path);

        Assert.Empty(serviceProvider.GetRequiredService<ProvisionedSecretsWait>().Missing());
    }

    /// <summary>
    /// A local run starts without a client. Most apps never call a Maskinporten-protected API, and a developer
    /// working on one of those should not have to store a client before the app will run at all. What it costs
    /// is the first token request, which fails with the command that stores one - said once at startup too, so
    /// that a developer who does need a client is not left to discover it from a failing request.
    /// </summary>
    [Fact]
    public async Task Host_Starts_WhenNothingIsStoredLocally()
    {
        using var tempDirectory = new TempDirectory();
        using IHost host = BuildAppHost(_localtestHostName, tempDirectory.Path);

        await host.StartAsync();
        await host.StopAsync();

        FakeLogRecord startupLine = Assert.Single(
            host.Services.GetFakeLogCollector().GetSnapshot(),
            log =>
                log.Level == LogLevel.Information
                && log.Message.Contains("No Maskinporten client is stored", StringComparison.Ordinal)
        );
        Assert.Contains("The app starts without one", startupLine.Message, StringComparison.Ordinal);
        Assert.Contains("studioctl app maskinporten set", startupLine.Message, StringComparison.Ordinal);

        var exception = Assert.Throws<OptionsValidationException>(() =>
            host.Services.GetRequiredService<IOptions<MaskinportenSettings>>().Value
        );
        Assert.Contains("studioctl app maskinporten set", exception.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(_platformHostName)]
    [InlineData(_localtestHostName)]
    public async Task Host_Starts_WhenTheClientIsProvisioned(string hostName)
    {
        using var tempDirectory = new TempDirectory();
        await WriteSettings(tempDirectory.Path, "provisioned-client");
        using IHost host = BuildAppHost(hostName, tempDirectory.Path);

        await host.StartAsync();
        await host.StopAsync();

        var settings = host.Services.GetRequiredService<IOptions<MaskinportenSettings>>().Value;
        Assert.Equal("provisioned-client", settings.ClientId);
        Assert.DoesNotContain(
            host.Services.GetFakeLogCollector().GetSnapshot(),
            log => log.Message.Contains("No Maskinporten client is stored", StringComparison.Ordinal)
        );
    }

    /// <summary>
    /// The Maskinporten options exactly as an app binds them, through the real registration: the platform
    /// names the runtime directory, and the app's own configuration adds
    /// <paramref name="appConfiguration"/> on top - which is the thing that must never reach the credentials.
    /// </summary>
    private static ServiceProvider BuildAppProvider(
        string hostName,
        string secretsDirectory,
        params (string Key, string? Value)[] appConfiguration
    )
    {
        var services = new ServiceCollection();
        services.AddSingleton<IConfiguration>(
            new ConfigurationBuilder()
                .AddInMemoryCollection(ConfigurationWith(secretsDirectory, appConfiguration))
                .Build()
        );
        AddMaskinportenTenant(services, hostName);

        return services.BuildStrictServiceProvider();
    }

    /// <summary>
    /// The same registration inside a host, so that the startup check runs. Logging is collected rather than
    /// discarded: on a local run what the startup check says is the whole of what a developer gets.
    /// </summary>
    private static IHost BuildAppHost(string hostName, string secretsDirectory)
    {
        HostApplicationBuilder builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings());
        builder.Configuration.AddInMemoryCollection(ConfigurationWith(secretsDirectory, []));
        builder.Services.AddFakeLogging();
        AddMaskinportenTenant(builder.Services, hostName);

        return builder.Build();
    }

    private static void AddMaskinportenTenant(IServiceCollection services, string hostName)
    {
        services.AddRuntimeEnvironment();
        // The startup check logs, and a container built without a host has no logging of its own.
        services.AddLogging();
        services.Configure<GeneralSettings>(options => options.HostName = hostName);
        services.Configure<PlatformSettings>(settings => TestRuntimeConfiguration.Fill(settings));
        services.AddMaskinportenSettings();
    }

    /// <summary>
    /// The app's configuration: the runtime directory whose provisioned secrets are <paramref name="secretsDirectory"/>,
    /// plus whatever the app itself supplies.
    /// </summary>
    private static IEnumerable<KeyValuePair<string, string?>> ConfigurationWith(
        string secretsDirectory,
        (string Key, string? Value)[] appConfiguration
    ) =>
        [
            .. RuntimeDirectoryTestEnvironment.VariablesFor(Path.GetDirectoryName(secretsDirectory)!),
            .. appConfiguration.Select(value => new KeyValuePair<string, string?>(value.Key, value.Value)),
        ];

    /// <summary>
    /// The configured client id, or <c>null</c> while the settings are still unreadable — polling for a file
    /// that has not appeared yet means reading options that do not validate.
    /// </summary>
    private static string? TryReadClientId(IOptionsMonitor<MaskinportenSettings> options)
    {
        try
        {
            return options.CurrentValue.ClientId;
        }
        catch (OptionsValidationException)
        {
            return null;
        }
    }

    private static async Task WriteSettings(string secretsDirectory, string clientId, DateTime? lastWriteTimeUtc = null)
    {
        string path = Path.Join(secretsDirectory, _fileName);
        await File.WriteAllTextAsync(path, SettingsJson(clientId));

        if (lastWriteTimeUtc is not null)
        {
            // The polling watcher compares write times, so a rotation needs one that is visibly newer.
            File.SetLastWriteTimeUtc(path, lastWriteTimeUtc.Value);
        }
    }

    private static string SettingsJson(string clientId) =>
        RuntimeDirectoryTestEnvironment.CreateMaskinportenSettingsJson(clientId);

    /// <summary>
    /// A runtime directory. <see cref="Path"/> is its provisioned secrets, where the tests write.
    /// </summary>
    private sealed class TempDirectory : IDisposable
    {
        private readonly string _root = RuntimeDirectoryTestEnvironment.Create(
            Directory.CreateTempSubdirectory().FullName
        );

        public string Path => RuntimeDirectoryTestEnvironment.ProvisionedSecretsOf(_root);

        public void Dispose() => Directory.Delete(_root, recursive: true);
    }
}
