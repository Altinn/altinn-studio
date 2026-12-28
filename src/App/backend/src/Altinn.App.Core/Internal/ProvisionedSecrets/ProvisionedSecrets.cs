using Altinn.App.Core.Internal.App;
using Altinn.App.Core.Internal.Runtime;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Options;

namespace Altinn.App.Core.Internal.ProvisionedSecrets;

/// <summary>
/// <para>The secrets we provision for the app libraries, read from the runtime directory's provisioned secrets
/// through a configuration root of their own.</para>
/// <para>That root is never added to the app's own configuration root, and the app's is never added to this
/// one. Nothing an app supplies — a configuration section, an environment variable, a
/// <c>Configure&lt;T&gt;</c> call — can reach a provisioned secret, so what we provisioned is what the app gets.
/// The app's configuration reads every other JSON file of the directory as the settings of a service the platform
/// provisioned for the app.</para>
/// <para>The file provider polls, because in a cluster this directory is a mounted Kubernetes Secret: a file that
/// appears or is rotated therefore reaches <see cref="IOptionsMonitor{TOptions}"/> consumers without a restart.</para>
/// <para>This is a DI singleton holding the built root open, and the container disposes it.</para>
/// </summary>
internal sealed class ProvisionedSecrets : IDisposable
{
    private readonly PhysicalFileProvider _fileProvider;
    private readonly IConfigurationRoot _root;

    /// <summary>
    /// The absolute path of the directory the secrets are read from.
    /// </summary>
    public string Directory { get; }

    /// <summary>
    /// The channel over <paramref name="directory"/>.
    /// </summary>
    /// <param name="directory">The runtime directory's provisioned secrets.</param>
    internal ProvisionedSecrets(string directory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);

        Directory = Path.GetFullPath(directory);
        _fileProvider = new PhysicalFileProvider(Directory)
        {
            // Kubernetes updates a mounted volume by swapping the ..data symlink, which only polling sees.
            UsePollingFileWatcher = true,
            UseActivePolling = true,
        };

        var builder = new ConfigurationBuilder();
        foreach (ProvisionedSecretFile file in ProvisionedSecretFiles.All)
        {
            // optional: true is a provider-level setting and nothing more. Every tenant validates its file -
            // at host startup, or on first use where a tenant deliberately starts without one - so a missing
            // file is reported there, with a message that says what to do about it.
            builder.AddJsonFile(provider: _fileProvider, path: file.FileName, optional: true, reloadOnChange: true);
        }

        _root = builder.Build();
    }

    /// <summary>
    /// The contents of <paramref name="file"/>, as a configuration section to bind options against.
    /// </summary>
    /// <param name="file">One of the files in <see cref="ProvisionedSecretFiles.All"/>.</param>
    public IConfiguration Section(ProvisionedSecretFile file) => _root.GetSection(file.SectionName);

    /// <summary>
    /// Where <paramref name="file"/> is provisioned, as an absolute path.
    /// </summary>
    /// <param name="file">One of the files in <see cref="ProvisionedSecretFiles.All"/>.</param>
    public string PathOf(ProvisionedSecretFile file) => Path.Join(Directory, file.FileName);

    /// <summary>
    /// Whether <paramref name="file"/> is there. The runtime mounts the app's Secret as it is, so a file appears when
    /// the platform writes it, which can be after the app has started.
    /// </summary>
    /// <param name="file">One of the files in <see cref="ProvisionedSecretFiles.All"/>.</param>
    public bool Has(ProvisionedSecretFile file) => File.Exists(PathOf(file));

    /// <summary>
    /// The channel over the provisioned secrets of the runtime directory that <paramref name="configuration"/>
    /// names.
    /// </summary>
    /// <param name="configuration">The app's own configuration.</param>
    /// <exception cref="ApplicationConfigException">The runtime directory is not there.</exception>
    internal static ProvisionedSecrets FromConfiguration(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        return new ProvisionedSecrets(RuntimeDirectory.Require(configuration).ProvisionedSecrets);
    }

    public void Dispose()
    {
        (_root as IDisposable)?.Dispose();
        _fileProvider.Dispose();
    }
}
