using System.Security.Cryptography;
using System.Text;
using Altinn.App.Core.Features.Payment.Exceptions;
using Altinn.App.Core.Infrastructure.Clients.Secrets;
using Microsoft.Extensions.Options;

namespace Altinn.App.Core.Features.Payment.Processors.Nets;

/// <summary>
/// Provides rotating webhook secrets used as the shared secret for Nets payment webhook callbacks.
/// The underlying rotating <see cref="AppCode"/> values are derived into Nets-compatible strings
/// (Nets requires the webhook Authorization value to be 8-64 alphanumeric characters).
/// </summary>
internal interface INetsWebhookSecretProvider
{
    /// <summary>
    /// Gets the webhook secret to send to Nets when registering a webhook, derived from the code
    /// <see cref="AppCodeRotation.SelectSigningCode"/> picks, so that every pod knows it before Nets calls back.
    /// </summary>
    string GetSigningSecret();

    /// <summary>
    /// Returns true if <c>AppCodes:PaymentsCallback</c> has a code <see cref="GetSigningSecret"/> can sign with: one
    /// that has not expired.
    /// </summary>
    bool HasSigningCode();

    /// <summary>
    /// Returns true if the provided <c>Authorization</c> header value matches any of the currently valid
    /// webhook secrets in the rotation. The comparison is constant-time.
    /// </summary>
    bool IsValidIncomingSecret(string? providedSecret);
}

/// <inheritdoc />
internal sealed class NetsWebhookSecretProvider(
    IOptionsMonitor<AppCodesSettings> options,
    TimeProvider? timeProvider = null
) : INetsWebhookSecretProvider
{
    private readonly TimeProvider _timeProvider = timeProvider ?? TimeProvider.System;

    public string GetSigningSecret()
    {
        AppCode code =
            AppCodeRotation.SelectSigningCode(GetCodes(), _timeProvider.GetUtcNow())
            ?? throw new PaymentException(
                "AppCodes:PaymentsCallback contains only expired codes. At least one non-expired code is required "
                    + "to register a Nets webhook."
            );
        return DeriveWebhookSecret(code);
    }

    public bool HasSigningCode() =>
        options.CurrentValue.PaymentsCallback is { Count: > 0 } codes
        && AppCodeRotation.SelectSigningCode(codes, _timeProvider.GetUtcNow()) is not null;

    public bool IsValidIncomingSecret(string? providedSecret)
    {
        var providedBytes = Encoding.UTF8.GetBytes(providedSecret ?? string.Empty);
        var codes = GetCodes();
        bool matched = false;
        // Check every code without short-circuiting to keep timing constant.
        for (int i = 0; i < codes.Count; i++)
        {
            var expectedBytes = Encoding.UTF8.GetBytes(DeriveWebhookSecret(codes[i]));
            if (CryptographicOperations.FixedTimeEquals(providedBytes, expectedBytes))
            {
                matched = true;
            }
        }
        return matched;
    }

    private List<AppCode> GetCodes()
    {
        var codes = options.CurrentValue.PaymentsCallback;
        if (codes is null or { Count: 0 })
            throw new PaymentException(
                "AppCodes:PaymentsCallback is not configured. Ensure the app-codes secret is mounted."
            );
        return codes;
    }

    /// <summary>
    /// Derives a Nets-compatible webhook secret from an <see cref="AppCode"/>.
    /// </summary>
    /// <remarks>
    /// Nets Easy documents that the webhook <c>Authorization</c> value must be between 8 and 64 characters
    /// long and contain only alphanumeric characters. Raw <see cref="AppCode.Code"/> values come from the
    /// rotating app-codes secret and may contain characters outside that set (for example underscores in
    /// base64url-style values). To guarantee Nets accepts the value regardless of how the app-code was
    /// generated, we derive a stable 64-character lowercase hex string by SHA-256 hashing the raw code —
    /// hex is a strict subset of alphanumeric and the length fits within the 8-64 bound. The same
    /// derivation is applied on both the signing side (when registering the webhook with Nets) and the
    /// validation side (when an incoming callback is checked), so the transformation is invisible to
    /// callers.
    /// </remarks>
    private static string DeriveWebhookSecret(AppCode code)
    {
        Span<byte> hash = stackalloc byte[32];
        SHA256.HashData(Encoding.UTF8.GetBytes(code.Code), hash);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }
}
