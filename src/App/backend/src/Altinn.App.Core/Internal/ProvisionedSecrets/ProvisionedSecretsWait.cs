namespace Altinn.App.Core.Internal.ProvisionedSecrets;

/// <summary>
/// <para>Which of the files the libraries host a deployed app waits for. The runtime operator writes them into the
/// app's Secret, and the runtime mounts the Secret as it is, so a new app can start before the operator has written
/// one. A deployed app then starts without it, reports not ready on its readiness path until every file is there, and
/// turns ready when the last one appears, without a restart.</para>
/// <para>A local run waits for nothing. studioctl writes the files before it starts the app, and a file that is missing
/// fails where it is read, with a message that says how to supply it.</para>
/// </summary>
/// <param name="secrets">The channel the files are read through.</param>
/// <param name="runtimeEnvironment">The platform the app is running on.</param>
internal sealed class ProvisionedSecretsWait(ProvisionedSecrets secrets, RuntimeEnvironment runtimeEnvironment)
{
    /// <summary>
    /// Whether the app waits for <paramref name="file"/>: it is deployed, and the file is not there.
    /// </summary>
    /// <param name="file">One of the files in <see cref="ProvisionedSecretFiles.All"/>.</param>
    public bool WaitsFor(ProvisionedSecretFile file) => !runtimeEnvironment.IsLocaltestPlatform() && !secrets.Has(file);

    /// <summary>
    /// The files the app waits for, in the order of <see cref="ProvisionedSecretFiles.All"/>.
    /// </summary>
    public IReadOnlyList<ProvisionedSecretFile> Missing() => [.. ProvisionedSecretFiles.All.Where(WaitsFor)];

    /// <summary>
    /// Where the app waits for <paramref name="files"/>, for a message.
    /// </summary>
    /// <param name="files">Files the app waits for.</param>
    public string Describe(IEnumerable<ProvisionedSecretFile> files) =>
        $"The app waits for the platform to provision {string.Join(", ", files.Select(file => file.FileName))} "
        + $"into '{secrets.Directory}', and is not ready until it has.";
}
