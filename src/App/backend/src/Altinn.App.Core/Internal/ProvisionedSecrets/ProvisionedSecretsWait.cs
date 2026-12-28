namespace Altinn.App.Core.Internal.ProvisionedSecrets;

/// <summary>
/// <para>Which of the files the libraries host a deployed app waits for. The runtime operator writes them into the
/// app's Secret, and the runtime mounts the Secret as it is, so a new app can start before the operator has written
/// one. A deployed app then starts without it, and reports not ready on its readiness path until every file is there
/// and meets its <see cref="IProvisionedSecretRule"/>, the rule its startup check also holds it to. A file that
/// appears or is mended turns the app ready without a restart, and one that turns unusable turns it not ready.</para>
/// <para>A local run waits for nothing. studioctl writes the files before it starts the app, and a file that is missing
/// fails where it is read, with a message that says how to supply it.</para>
/// </summary>
/// <param name="secrets">The channel the files are read through.</param>
/// <param name="runtimeEnvironment">The platform the app is running on.</param>
/// <param name="rules">The rule of each file whose contents the app binds.</param>
internal sealed class ProvisionedSecretsWait(
    ProvisionedSecrets secrets,
    RuntimeEnvironment runtimeEnvironment,
    IEnumerable<IProvisionedSecretRule> rules
)
{
    private readonly IProvisionedSecretRule[] _rules = [.. rules];

    /// <summary>
    /// The directory the files are read from.
    /// </summary>
    public string Directory => secrets.Directory;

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
    /// Why a deployed app is not ready: the files it waits for, and each file that is there but fails its rule. Nothing
    /// when every file is there and usable, and always nothing in a local run. Of each file it asks only whether it is
    /// there, and it checks what the app already holds from the file rather than reading it again.
    /// </summary>
    public string? WhyNotReady()
    {
        if (runtimeEnvironment.IsLocaltestPlatform())
        {
            return null;
        }

        List<string> reasons = [];
        IReadOnlyList<ProvisionedSecretFile> missing = Missing();
        if (missing.Count > 0)
        {
            reasons.Add(Describe(missing));
        }

        foreach (IProvisionedSecretRule rule in _rules.Where(rule => !missing.Contains(rule.File)))
        {
            IReadOnlyList<string> failures = rule.Failures();
            if (failures.Count > 0)
            {
                reasons.Add(
                    $"The app cannot use {rule.File.FileName} in '{secrets.Directory}', and is not ready until the "
                        + $"platform provisions one it can: {string.Join(" ", failures)}"
                );
            }
        }

        return reasons.Count == 0 ? null : string.Join(" ", reasons);
    }

    /// <summary>
    /// Where the app waits for <paramref name="files"/>, for a message.
    /// </summary>
    /// <param name="files">Files the app waits for.</param>
    public string Describe(IEnumerable<ProvisionedSecretFile> files) =>
        $"The app waits for the platform to provision {string.Join(", ", files.Select(file => file.FileName))} "
        + $"into '{secrets.Directory}', and is not ready until it has.";
}
