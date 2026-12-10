using Altinn.App.Core.Internal.App;
using Altinn.App.Core.Internal.ProvisionedSecrets;
using Altinn.App.Core.Internal.Runtime;
using Altinn.App.Tests.Common;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

// The type under test shares its name with the last segment of its namespace, so a test namespace mirroring the
// folder would hide it: C# finds the sibling namespace before the imported type.
namespace Altinn.App.Core.Tests.Internal;

public sealed class ProvisionedSecretsTests
{
    private const string _maskinportenFileName = "maskinporten-settings.json";

    private static readonly ProvisionedSecretFile _maskinporten = ProvisionedSecretFiles.Maskinporten;

    [Fact]
    public void PathOf_IsTheFileInTheRuntimeDirectorysProvisionedSecrets()
    {
        using var tempDirectory = new TempDirectory();

        using var secrets = CreateChannel(tempDirectory);

        Assert.Equal(
            Path.Join(tempDirectory.Root, "provisioned-secrets", _maskinportenFileName),
            secrets.PathOf(_maskinporten)
        );
    }

    [Fact]
    public void Section_IsEmpty_WhenTheFileDoesNotExist()
    {
        using var tempDirectory = new TempDirectory();

        using var secrets = CreateChannel(tempDirectory);

        Assert.Null(secrets.Section(_maskinporten)["clientId"]);
    }

    [Fact]
    public async Task Section_ReadsTheProvisionedFile()
    {
        using var tempDirectory = new TempDirectory();
        await File.WriteAllTextAsync(
            Path.Join(tempDirectory.Path, _maskinportenFileName),
            CreateSettingsJson("provisioned-client")
        );

        using var secrets = CreateChannel(tempDirectory);

        Assert.Equal("provisioned-client", secrets.Section(_maskinporten)["clientId"]);
    }

    [Fact]
    public async Task Section_ReadsAFileProvisionedAfterTheChannelWasBuilt()
    {
        // Every file is optional and the provider polls, so one the platform writes after the app started is
        // picked up without a restart.
        using var tempDirectory = new TempDirectory();

        using var secrets = CreateChannel(tempDirectory);
        Assert.Null(secrets.Section(_maskinporten)["clientId"]);

        await File.WriteAllTextAsync(
            Path.Join(tempDirectory.Path, _maskinportenFileName),
            CreateSettingsJson("client-after")
        );

        await Wait.Until(() => secrets.Section(_maskinporten)["clientId"] == "client-after", TimeSpan.FromSeconds(30));
    }

    [LinuxOnlyFact]
    public async Task Section_Reloads_WhenTheKubernetesDataSymlinkChanges()
    {
        using var tempDirectory = new TempDirectory();
        var projectedVolume = new KubernetesProjectedVolume(tempDirectory.Path);
        projectedVolume.WriteVersion(
            KubernetesProjectedVolume.InitialVersionDirectoryName,
            _maskinportenFileName,
            CreateSettingsJson("client-before"),
            KubernetesProjectedVolume.InitialVersionLastWriteTimeUtc
        );
        projectedVolume.CreateSymlinks(KubernetesProjectedVolume.InitialVersionDirectoryName, _maskinportenFileName);

        using var secrets = CreateChannel(tempDirectory);
        Assert.Equal("client-before", secrets.Section(_maskinporten)["clientId"]);

        projectedVolume.WriteVersion(
            KubernetesProjectedVolume.UpdatedVersionDirectoryName,
            _maskinportenFileName,
            CreateSettingsJson("client-after"),
            KubernetesProjectedVolume.UpdatedVersionLastWriteTimeUtc
        );
        projectedVolume.SwapDataSymlink(KubernetesProjectedVolume.UpdatedVersionDirectoryName);

        await Wait.Until(() => secrets.Section(_maskinporten)["clientId"] == "client-after", TimeSpan.FromSeconds(30));
    }

    /// <summary>
    /// The channel is opened at host startup rather than the first time a tenant wants a secret, so an app outside
    /// runtime version 9's setup fails to start instead of failing one request hours later.
    /// </summary>
    [Fact]
    public async Task Host_DoesNotStart_WithoutARuntimeDirectory()
    {
        using IHost host = BuildChannelHost();

        var exception = await Assert.ThrowsAsync<ApplicationConfigException>(() => host.StartAsync());

        Assert.Contains(RuntimeDirectory.VariableName, exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Host_Starts_WithARuntimeDirectory()
    {
        using var tempDirectory = new TempDirectory();
        using IHost host = BuildChannelHost(RuntimeDirectoryTestEnvironment.VariablesFor(tempDirectory.Root));

        await host.StartAsync();
        await host.StopAsync();

        var secrets = host.Services.GetRequiredService<ProvisionedSecrets>();
        Assert.Equal(Path.GetFullPath(tempDirectory.Path), secrets.Directory);
    }

    /// <summary>
    /// A host with nothing in it but the channel, so that what fails startup is the channel alone.
    /// </summary>
    private static IHost BuildChannelHost(IEnumerable<KeyValuePair<string, string?>>? configuration = null)
    {
        HostApplicationBuilder builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings());
        builder.Configuration.AddInMemoryCollection(configuration ?? []);
        builder.Services.AddLogging();
        builder.Services.AddProvisionedSecrets();

        return builder.Build();
    }

    private static ProvisionedSecrets CreateChannel(TempDirectory directory) =>
        ProvisionedSecrets.FromConfiguration(
            new ConfigurationBuilder()
                .AddInMemoryCollection(RuntimeDirectoryTestEnvironment.VariablesFor(directory.Root))
                .Build()
        );

    private static string CreateSettingsJson(string clientId) =>
        $$"""
            {
              "MaskinportenSettings": {
                "authority": "https://test.maskinporten.no/",
                "clientId": "{{clientId}}"
              }
            }
            """;

    /// <summary>
    /// A runtime directory. <see cref="Path"/> is its provisioned secrets, where the tests write.
    /// </summary>
    private sealed class TempDirectory : IDisposable
    {
        public TempDirectory() =>
            Root = RuntimeDirectoryTestEnvironment.Create(Directory.CreateTempSubdirectory().FullName);

        public string Root { get; }

        public string Path => RuntimeDirectoryTestEnvironment.ProvisionedSecretsOf(Root);

        public void Dispose() => Directory.Delete(Root, recursive: true);
    }
}
