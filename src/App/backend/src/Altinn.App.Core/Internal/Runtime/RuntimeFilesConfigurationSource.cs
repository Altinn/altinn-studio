using Altinn.App.Core.Internal.App;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Primitives;

namespace Altinn.App.Core.Internal.Runtime;

/// <summary>
/// One subdirectory of the runtime directory as a source of the app's configuration: every JSON file in it, in
/// ordinal order of the file names, so that a file named later wins.
/// </summary>
/// <param name="Directory">The subdirectory.</param>
/// <param name="Layer">Which layer of the app's configuration it is.</param>
internal sealed record RuntimeFilesConfigurationSource(string Directory, RuntimeLayer Layer) : IConfigurationSource
{
    /// <summary>
    /// The files in the subdirectory that are not part of the app's configuration, by name, without regard to case.
    /// </summary>
    public IReadOnlySet<string> Excluded { get; init; } = new HashSet<string>();

    public IConfigurationProvider Build(IConfigurationBuilder builder) => new RuntimeFilesConfigurationProvider(this);
}

/// <summary>
/// The layers of the app's configuration that come from the runtime directory, the three highest.
/// </summary>
internal enum RuntimeLayer
{
    /// <summary>The app's secrets, below runtime configuration so that no secret can change a value we own.</summary>
    AppSecrets,

    /// <summary>
    /// The services the platform provisioned for the app, such as a database: every JSON file in the provisioned
    /// secrets that the libraries do not host, one for each service. Above the app's secrets, since the platform owns
    /// them.
    /// </summary>
    ProvisionedServices,

    /// <summary>Runtime configuration, the highest layer.</summary>
    RuntimeConfiguration,
}

/// <summary>
/// <para>Reads the JSON files of a runtime subdirectory. It lists the files when it is built, so a new file reaches
/// the app when it restarts, and reloads them when one changes.</para>
/// <para>The runtime replaces a file in one step, but a file can still be wrong. A reload that fails keeps the last
/// files that were read, where the JSON provider of ASP.NET Core would clear them, and says why in
/// <see cref="ReloadFailed"/>. At startup a file that can't be read stops the app.</para>
/// </summary>
internal sealed class RuntimeFilesConfigurationProvider : ConfigurationProvider, IDisposable
{
    private readonly PhysicalFileProvider _fileProvider;
    private readonly IReadOnlyList<string> _files;
    private readonly IDisposable _changeRegistration;

    public RuntimeFilesConfigurationProvider(RuntimeFilesConfigurationSource source)
    {
        Source = source;
        _files =
        [
            .. System
                .IO.Directory.GetFiles(source.Directory, "*.json", SearchOption.TopDirectoryOnly)
                .Select(Path.GetFileName)
                .OfType<string>()
                .Where(file => !source.Excluded.Contains(file))
                .Order(StringComparer.Ordinal),
        ];
        _fileProvider = new PhysicalFileProvider(source.Directory)
        {
            // Kubernetes updates a mounted volume by swapping the ..data symlink, which only polling sees.
            UsePollingFileWatcher = true,
            UseActivePolling = true,
        };
        _changeRegistration = ChangeToken.OnChange(
            () => new CompositeChangeToken([.. _files.Select(_fileProvider.Watch)]),
            Reload
        );
    }

    /// <summary>The subdirectory this provider reads.</summary>
    public RuntimeFilesConfigurationSource Source { get; }

    /// <summary>
    /// Raised when a changed file could not be read, and the last files that were read stay in use.
    /// </summary>
    public event Action<RuntimeFilesConfigurationProvider, Exception>? ReloadFailed;

    /// <summary>
    /// Decides whether changed files apply, such as the libraries' startup check that keeps a change from leaving out a
    /// required value. A change it refuses keeps the last files that were read.
    /// </summary>
    public Func<IReadOnlyDictionary<string, string?>, bool>? Accept { get; set; }

    public override void Load() => Data = Read();

    private void Reload()
    {
        Dictionary<string, string?> data;
        try
        {
            data = Read();
        }
        catch (Exception e)
        {
            ReloadFailed?.Invoke(this, e);
            return;
        }

        if (Accept?.Invoke(data) == false)
        {
            return;
        }

        Data = data;

        OnReload();
    }

    private Dictionary<string, string?> Read()
    {
        var data = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        foreach (string file in _files)
        {
            string path = Path.Join(Source.Directory, file);
            IConfigurationRoot contents;
            try
            {
                using FileStream stream = File.OpenRead(path);
                contents = new ConfigurationBuilder().AddJsonStream(stream).Build();
            }
            catch (Exception e) when (e is IOException or FormatException or System.Text.Json.JsonException)
            {
                throw new ApplicationConfigException($"The runtime file '{path}' could not be read: {e.Message}", e);
            }

            foreach ((string key, string? value) in contents.AsEnumerable())
            {
                if (value is not null)
                {
                    data[key] = value;
                }
            }
        }

        return data;
    }

    public override string ToString() => $"{nameof(RuntimeFilesConfigurationProvider)} for '{Source.Directory}'";

    public void Dispose()
    {
        _changeRegistration.Dispose();
        _fileProvider.Dispose();
    }
}
