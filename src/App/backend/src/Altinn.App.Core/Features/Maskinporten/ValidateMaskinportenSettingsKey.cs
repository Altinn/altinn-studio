using Altinn.App.Core.Features.Maskinporten.Exceptions;
using Altinn.App.Core.Features.Maskinporten.Models;
using Microsoft.Extensions.Options;

namespace Altinn.App.Core.Features.Maskinporten;

/// <summary>
/// <para>Whether the credentials hold a private key the client can sign with: <see cref="MaskinportenSettings.Jwk"/>
/// or <see cref="MaskinportenSettings.JwkBase64"/>, converted by <see cref="MaskinportenSettings.GetJsonWebKey"/>, the
/// conversion the client signs with. The message names the field and never the key.</para>
/// <para>Empty credentials are <see cref="ValidateMaskinportenSettingsProvisioned"/>'s to describe, so this validator
/// steps aside for them. Like the other validators it runs whenever the credentials are read: a deployed app with no
/// usable key is not ready, or does not start, while a local run starts and fails its first token request.</para>
/// </summary>
internal sealed class ValidateMaskinportenSettingsKey : IValidateOptions<MaskinportenSettings>
{
    public ValidateOptionsResult Validate(string? name, MaskinportenSettings options)
    {
        if (options.Jwk is null && string.IsNullOrWhiteSpace(options.JwkBase64))
        {
            bool nothingWasRead =
                string.IsNullOrWhiteSpace(options.Authority) && string.IsNullOrWhiteSpace(options.ClientId);
            return nothingWasRead
                ? ValidateOptionsResult.Skip
                : ValidateOptionsResult.Fail(
                    $"MaskinportenSettings has no private key: neither {nameof(MaskinportenSettings.Jwk)} nor "
                        + $"{nameof(MaskinportenSettings.JwkBase64)} is set."
                );
        }

        try
        {
            _ = options.GetJsonWebKey();
            return ValidateOptionsResult.Success;
        }
        catch (MaskinportenConfigurationException)
        {
            // The conversion's message can quote the key, so only the field is named.
            string field = string.IsNullOrWhiteSpace(options.JwkBase64)
                ? nameof(MaskinportenSettings.Jwk)
                : nameof(MaskinportenSettings.JwkBase64);
            return ValidateOptionsResult.Fail(
                $"MaskinportenSettings.{field} is not a usable private key: it must be a JSON web key with every "
                    + "component of an RSA private key"
                    + (field == nameof(MaskinportenSettings.JwkBase64) ? ", encoded as base64." : ".")
            );
        }
    }
}
