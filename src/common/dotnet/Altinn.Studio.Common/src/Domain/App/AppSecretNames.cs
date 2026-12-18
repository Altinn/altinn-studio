namespace Altinn.Studio.Common.Domain.App;

/// <summary>
/// How an app reads a secret from the service owner's vault. The runtime writes the secrets into the app's
/// configuration, and a secret's name gives its key: <c>Section--Key</c> becomes <c>Section:Key</c>. The
/// <see href="https://github.com/Altinn/altinn-studio/tree/main/src/common/app-contract/testdata/app-secrets">specification
/// of the app secrets file</see> has the cases.
/// </summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
static class AppSecretNames
{
    private const string Separator = "--";

    /// <summary>
    /// The configuration key of a secret the app reads under its own name, as it does a shared secret that
    /// <c>secrets.names</c> lists or <c>secrets.all</c> gives, or <c>null</c> for a name the vault cannot have.
    /// </summary>
    /// <param name="name">The secret's name in the vault.</param>
    public static string? ConfigurationKey(string name) =>
        SecretAccess.IsSecretName(name)
            ? string.Join(":", name.Split(new[] { Separator }, System.StringSplitOptions.None))
            : null;
}
