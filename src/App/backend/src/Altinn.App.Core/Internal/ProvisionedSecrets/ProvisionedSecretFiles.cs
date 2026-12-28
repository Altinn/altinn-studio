namespace Altinn.App.Core.Internal.ProvisionedSecrets;

/// <summary>
/// <para>Every file in the runtime directory's provisioned secrets that the libraries host. They are read through
/// <see cref="ProvisionedSecrets"/> and nowhere else.</para>
/// <para>Both are secrets we issue, provision and rotate for the app, and neither is an app's to supply.</para>
/// </summary>
internal static class ProvisionedSecretFiles
{
    /// <summary>
    /// The credentials of the app's one Maskinporten identity.
    /// </summary>
    public static readonly ProvisionedSecretFile Maskinporten = new(
        "maskinporten-settings.json",
        "MaskinportenSettings"
    );

    /// <summary>
    /// The app's callback verification codes: the shared secrets it signs and verifies the callbacks of the
    /// workflow engine, the notification service and the payment provider with.
    /// </summary>
    public static readonly ProvisionedSecretFile AppCodes = new("app-codes.json", "AppCodes");

    /// <summary>
    /// Every hosted file.
    /// </summary>
    public static IReadOnlyList<ProvisionedSecretFile> All { get; } = [Maskinporten, AppCodes];

    /// <summary>
    /// The names of the hosted files, without regard to case. Every other JSON file in the provisioned secrets is the
    /// settings of a service the platform provisioned for the app, which the app reads as configuration.
    /// </summary>
    public static IReadOnlySet<string> FileNames { get; } =
        All.Select(file => file.FileName).ToHashSet(StringComparer.OrdinalIgnoreCase);
}
