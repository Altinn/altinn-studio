using Altinn.App.Core.Internal.App;
using Altinn.App.Core.Internal.ProvisionedSecrets;
using Altinn.App.Core.Internal.Runtime;
using Microsoft.Extensions.Configuration.EnvironmentVariables;
using Microsoft.Extensions.Configuration.Json;

namespace Altinn.App.Api.Extensions;

/// <summary>
/// <para>Sets up the sources of the app's configuration, from the lowest to the highest:</para>
/// <list type="number">
/// <item>defaults in the app libraries, for the app's own configuration only</item>
/// <item><c>appsettings.json</c>, then <c>appsettings.{environment}.json</c></item>
/// <item>in Development only: user secrets, then <c>appsettings.Local.json</c></item>
/// <item>environment variables, then the command line</item>
/// <item>the app's secrets, from the runtime directory</item>
/// <item>the services the platform provisioned for the app, from the runtime directory's provisioned secrets</item>
/// <item>runtime configuration, from the runtime directory</item>
/// </list>
/// <para>ASP.NET Core adds the app settings files, user secrets, environment variables and the command line. Both
/// <c>AddAltinnAppServices</c> and <c>ConfigureAppWebHost</c> call <see cref="Add"/>, and the first call places the
/// libraries' sources by their layer, so the order of the calls in the app's <c>Program.cs</c> doesn't matter. A
/// source the app adds after them stops the app at startup (<see cref="AppConfigurationCheck"/>), since it could change
/// a value we own.</para>
/// </summary>
internal static class AppConfiguration
{
    private const string LocalSettingsFile = "appsettings.Local.json";

    // The file name ASP.NET Core's user secrets source reads.
    private const string UserSecretsFile = "secrets.json";

    /// <summary>
    /// Adds the libraries' sources to <paramref name="builder"/>, unless they are there.
    /// </summary>
    /// <param name="builder">The app's configuration.</param>
    /// <param name="environment">The host's environment.</param>
    /// <exception cref="ApplicationConfigException">The runtime directory is not there.</exception>
    internal static void Add(IConfigurationBuilder builder, IHostEnvironment environment)
    {
        if (builder.Sources.OfType<RuntimeFilesConfigurationSource>().Any())
        {
            return;
        }

        StudioctlLocalConfiguration.AddIfAvailable(builder, environment);

        if (environment.IsDevelopment())
        {
            builder.Sources.Insert(
                LocalSettingsPosition(builder.Sources, environment),
                new JsonConfigurationSource
                {
                    Path = LocalSettingsFile,
                    Optional = true,
                    ReloadOnChange = true,
                }
            );
        }

        IConfiguration configuration = builder as IConfiguration ?? builder.Build();
        RuntimeDirectory directory = RuntimeDirectory.Require(configuration);
        builder.Add(new RuntimeFilesConfigurationSource(directory.AppSecrets, RuntimeLayer.AppSecrets));
        // The libraries read the files they host there through ProvisionedSecrets, and never as configuration.
        builder.Add(
            new RuntimeFilesConfigurationSource(directory.ProvisionedSecrets, RuntimeLayer.ProvisionedServices)
            {
                Excluded = ProvisionedSecretFiles.FileNames,
            }
        );
        builder.Add(
            new RuntimeFilesConfigurationSource(directory.RuntimeConfiguration, RuntimeLayer.RuntimeConfiguration)
        );
    }

    /// <summary>
    /// Right after user secrets, or the app settings files when there are none, and in any case below environment
    /// variables.
    /// </summary>
    private static int LocalSettingsPosition(IList<IConfigurationSource> sources, IHostEnvironment environment)
    {
        string[] below = [UserSecretsFile, $"appsettings.{environment.EnvironmentName}.json", "appsettings.json"];
        foreach (string file in below)
        {
            int index = IndexOf(
                sources,
                source =>
                    source is JsonConfigurationSource json
                    && string.Equals(Path.GetFileName(json.Path), file, StringComparison.OrdinalIgnoreCase)
            );
            if (index >= 0)
            {
                return index + 1;
            }
        }

        int environmentVariables = IndexOf(sources, source => source is EnvironmentVariablesConfigurationSource);
        return environmentVariables >= 0 ? environmentVariables : sources.Count;
    }

    private static int IndexOf(IList<IConfigurationSource> sources, Func<IConfigurationSource, bool> match)
    {
        for (int i = sources.Count - 1; i >= 0; i--)
        {
            if (match(sources[i]))
            {
                return i;
            }
        }

        return -1;
    }
}

/// <summary>
/// Checks at startup that runtime configuration is the app's highest source of configuration, and logs a change to
/// a runtime file that could not be read.
/// </summary>
internal sealed class AppConfigurationCheck(IConfiguration configuration, ILogger<AppConfigurationCheck> logger)
    : IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken)
    {
        if (configuration is not IConfigurationRoot root)
        {
            return Task.CompletedTask;
        }

        List<IConfigurationProvider> providers = [.. root.Providers];
        int runtimeConfiguration = providers.FindIndex(provider =>
            provider is RuntimeFilesConfigurationProvider { Source.Layer: RuntimeLayer.RuntimeConfiguration }
        );
        if (runtimeConfiguration < 0)
        {
            throw new ApplicationConfigException(
                "The app's configuration has no runtime configuration. Call AddAltinnAppServices with the "
                    + "configuration of the app's WebApplicationBuilder."
            );
        }

        IConfigurationProvider[] after = [.. providers.Skip(runtimeConfiguration + 1)];
        if (after.Length > 0)
        {
            throw new ApplicationConfigException(
                "The app adds configuration after runtime configuration, which would let it change values the "
                    + "runtime owns. Remove it from Program.cs, or add it before AddAltinnAppServices: "
                    + string.Join("; ", after.Select(provider => provider.ToString()))
            );
        }

        foreach (RuntimeFilesConfigurationProvider provider in providers.OfType<RuntimeFilesConfigurationProvider>())
        {
            provider.ReloadFailed += (failed, exception) =>
                logger.LogError(
                    exception,
                    "A changed file in {file.directory} could not be read. The app keeps the values it read before.",
                    failed.Source.Directory
                );
        }

        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
