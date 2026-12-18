using System.Diagnostics;
using Altinn.App.Core.Internal.App;
using Microsoft.Extensions.Configuration;

namespace Altinn.App.Core.Internal.Runtime;

/// <summary>
/// <para>The runtime directory: where the runtime gives the app the values it owns, as files. Runtime version 9's
/// setup mounts it in a deployed app and names it in <see cref="VariableName"/>, and studioctl does the same for a
/// local run.</para>
/// <para>It holds one subdirectory per kind of value. Runtime configuration and the app's secrets become part of the
/// app's configuration. The provisioned secrets the libraries host never do:
/// <see cref="ProvisionedSecrets.ProvisionedSecrets"/> reads them by name. Every other JSON file there is the settings
/// of a service the platform provisioned for the app, such as a database, and becomes part of its configuration.</para>
/// </summary>
/// <param name="Path">The directory, as an absolute path.</param>
internal sealed record RuntimeDirectory(string Path)
{
    /// <summary>
    /// The startup value that says where the runtime directory is.
    /// </summary>
    internal const string VariableName = "ALTINN_RUNTIME_DIRECTORY";

    /// <summary>
    /// The runtime configuration: values we own, which no source of the app's can override.
    /// </summary>
    internal string RuntimeConfiguration => System.IO.Path.Join(Path, "runtime-config");

    /// <summary>
    /// The secrets from the service owner's vault that the app may read.
    /// </summary>
    internal string AppSecrets => System.IO.Path.Join(Path, "app-secrets");

    /// <summary>
    /// The secrets we provision for the app: the files the libraries host, which never become part of its
    /// configuration, and the settings of the services the platform provisioned for it, which do.
    /// </summary>
    internal string ProvisionedSecrets => System.IO.Path.Join(Path, "provisioned-secrets");

    /// <summary>
    /// Finds the runtime directory that <paramref name="configuration"/> names.
    /// </summary>
    /// <param name="configuration">The app's configuration, which the startup values are part of.</param>
    internal static RuntimeDirectoryLookup Find(IConfiguration configuration)
    {
        string? path = configuration[VariableName];
        if (string.IsNullOrWhiteSpace(path))
        {
            return new RuntimeDirectoryLookup.NotSet();
        }

        var directory = new RuntimeDirectory(System.IO.Path.GetFullPath(path));
        if (!Directory.Exists(directory.Path))
        {
            return new RuntimeDirectoryLookup.Missing(directory.Path);
        }

        foreach (
            string subdirectory in new[]
            {
                directory.RuntimeConfiguration,
                directory.AppSecrets,
                directory.ProvisionedSecrets,
            }
        )
        {
            if (!Directory.Exists(subdirectory))
            {
                return new RuntimeDirectoryLookup.Missing(subdirectory);
            }
        }

        return new RuntimeDirectoryLookup.Found(directory);
    }

    /// <summary>
    /// Finds the runtime directory, or refuses to go on. Without it the app is not on runtime version 9's setup, and
    /// would run without the values the runtime owns.
    /// </summary>
    /// <param name="configuration">The app's configuration, which the startup values are part of.</param>
    /// <exception cref="ApplicationConfigException">The runtime directory is not there.</exception>
    internal static RuntimeDirectory Require(IConfiguration configuration) =>
        Find(configuration) switch
        {
            RuntimeDirectoryLookup.Found found => found.Directory,
            RuntimeDirectoryLookup.NotSet => throw new ApplicationConfigException(
                NotOnVersion9Setup($"{VariableName} is not set", configuration)
            ),
            RuntimeDirectoryLookup.Missing missing => throw new ApplicationConfigException(
                NotOnVersion9Setup($"{VariableName} names '{missing.Path}', which does not exist", configuration)
            ),
            _ => throw new UnreachableException(),
        };

    /// <summary>
    /// Why the app cannot start. When the app tried to import its setup from studioctl and failed, it gives
    /// studioctl's reason, since the advice to have studioctl on PATH is wrong when studioctl is there and failed.
    /// </summary>
    private static string NotOnVersion9Setup(string what, IConfiguration configuration)
    {
        string notFound =
            $"The app libraries read the values the runtime owns from the runtime directory, and {what}. ";
        if (StudioctlAppEnvironment.ImportFailure(configuration) is { } failure)
        {
            return notFound
                + "A local run gets the directory from studioctl, and the app could not import it: "
                + failure;
        }

        return notFound
            + "A deployed app is most likely released without a runtime version: reference one exact version of the "
            + "Altinn.App packages, such as 9.0.0, and create a new release. A local run gets the directory from "
            + $"studioctl: start the app with 'studioctl app run --runtime-version {RuntimeContract.Version}', or "
            + "have studioctl on PATH for 'dotnet run' and an IDE. 'studioctl app env --runtime-version "
            + $"{RuntimeContract.Version}' in the app's folder shows the setup studioctl gives the app, or why it "
            + "refuses one.";
    }
}

/// <summary>
/// What looking for the runtime directory found.
/// </summary>
internal abstract record RuntimeDirectoryLookup
{
    private RuntimeDirectoryLookup() { }

    /// <summary>The directory and every subdirectory are there.</summary>
    /// <param name="Directory">The runtime directory.</param>
    internal sealed record Found(RuntimeDirectory Directory) : RuntimeDirectoryLookup;

    /// <summary>No startup value names a runtime directory.</summary>
    internal sealed record NotSet : RuntimeDirectoryLookup;

    /// <summary>The runtime directory, or one of its subdirectories, does not exist.</summary>
    /// <param name="Path">The directory that is missing.</param>
    internal sealed record Missing(string Path) : RuntimeDirectoryLookup;
}
