namespace Altinn.App.Core.Infrastructure.Clients.KeyVault;

/// <summary>
/// The principal <see cref="SecretsClient"/> reads the app's key vault as, from the <c>kvSetting</c> section.
/// </summary>
internal sealed class KeyVaultSettings
{
    // ! The platform supplies the section where SecretsClient is used.
    public string ClientId { get; set; } = null!;

    // ! The platform supplies the section where SecretsClient is used.
    public string ClientSecret { get; set; } = null!;

    // ! The platform supplies the section where SecretsClient is used.
    public string TenantId { get; set; } = null!;

    // ! The platform supplies the section where SecretsClient is used.
    public string SecretUri { get; set; } = null!;
}
