using System.Text;
using Altinn.App.Core.Infrastructure.Clients.Secrets;
using Microsoft.Extensions.Options;

namespace Altinn.App.Core.Internal.WorkflowEngine.Authentication;

/// <summary>
/// <para>Whether the app can use its <c>WorkflowEngineCallback</c> app codes. The workflow engine is mandatory, so
/// every app must be able to mint and validate callback tokens. In the cloud the operator provisions these codes;
/// locally studioctl supplies a dev code.</para>
/// <para>As an options validator it checks the codes themselves: that there are some, that each is long enough, and
/// that their Ids are unique. It runs whenever the codes are read, and a deployed app is not ready while it fails.
/// <see cref="ValidateNotAllExpired"/> checks that they have not all expired, which only
/// <see cref="AppCodesStartupCheck"/> adds: expired codes stop the host at startup, but codes that expire while the app
/// runs fail only the workflow engine's callbacks, not the app.</para>
/// </summary>
internal sealed class WorkflowCallbackAppCodesValidator : IValidateOptions<AppCodesSettings>
{
    // HS256 requires a key of at least 128 bits; shorter codes make token signing throw at enqueue time.
    private const int MinCodeBytes = 16;

    public ValidateOptionsResult Validate(string? name, AppCodesSettings options)
    {
        var codes = options.WorkflowEngineCallback;
        if (codes is null or { Count: 0 })
        {
            return ValidateOptionsResult.Fail(
                "AppCodes:WorkflowEngineCallback is not configured. The workflow engine requires at least one "
                    + "callback code to sign and validate callbacks. Ensure the app-codes secret is mounted (cloud) "
                    + "or that studioctl provides a local code (development)."
            );
        }

        if (codes.Exists(c => Encoding.UTF8.GetByteCount(c.Code) < MinCodeBytes))
        {
            return ValidateOptionsResult.Fail(
                $"AppCodes:WorkflowEngineCallback contains a code shorter than {MinCodeBytes} bytes. Callback "
                    + "tokens are signed with HMAC-SHA256, which requires a key of at least 128 bits."
            );
        }

        // Tokens are matched to their signing code via the Id (secret_id claim); duplicates would make
        // the lookup ambiguous and silently shadow one of the codes.
        var duplicateIds = codes
            .GroupBy(c => c.Id, StringComparer.Ordinal)
            .Where(g => g.Count() > 1)
            .Select(g => g.Key)
            .ToList();
        if (duplicateIds.Count > 0)
        {
            return ValidateOptionsResult.Fail(
                $"AppCodes:WorkflowEngineCallback contains duplicate Id values: {string.Join(", ", duplicateIds)}. "
                    + "Code Ids must be unique so callback tokens can be matched to the code that signed them."
            );
        }

        return ValidateOptionsResult.Success;
    }

    /// <summary>
    /// Fails when every one of <paramref name="options"/>' callback codes has expired at <paramref name="now"/>.
    /// It expects codes that <see cref="Validate"/> accepts.
    /// </summary>
    /// <param name="options">The app codes.</param>
    /// <param name="now">The time to check the codes against.</param>
    public static ValidateOptionsResult ValidateNotAllExpired(AppCodesSettings options, DateTimeOffset now) =>
        options.WorkflowEngineCallback.Exists(c => c.ExpiresAt > now)
            ? ValidateOptionsResult.Success
            : ValidateOptionsResult.Fail(
                "AppCodes:WorkflowEngineCallback contains only expired codes. At least one non-expired callback "
                    + "code is required."
            );
}
