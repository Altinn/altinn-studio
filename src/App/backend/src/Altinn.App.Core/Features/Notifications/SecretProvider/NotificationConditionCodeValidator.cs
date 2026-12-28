using System.Text;
using Altinn.App.Core.Constants;
using Altinn.App.Core.Features.Notifications.Exceptions;
using Altinn.App.Core.Infrastructure.Clients.Secrets;
using Microsoft.Extensions.Logging;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace Altinn.App.Core.Features.Notifications.SecretProvider;

/// <summary>
/// Validates JWT codes used for notification condition endpoints.
/// </summary>
public interface INotificationConditionCodeValidator
{
    /// <summary>
    /// Validates that the provided code is a valid JWT signed with the notification condition secret,
    /// and that it was issued for the specified instance.
    /// </summary>
    Task<bool> ValidateCode(string? code, Guid instanceGuid, Telemetry? telemetry = null);
}

/// <inheritdoc />
internal sealed class NotificationConditionCodeValidator(
    INotificationConditionSecretProvider secretProvider,
    ILogger<NotificationConditionCodeValidator> logger
) : INotificationConditionCodeValidator
{
    public async Task<bool> ValidateCode(string? code, Guid instanceGuid, Telemetry? telemetry = null)
    {
        using var activity = telemetry?.StartNotificationConditionValidateActivity(instanceGuid);

        if (string.IsNullOrWhiteSpace(code))
        {
            logger.LogWarning("Notification condition code validation failed: no code provided");
            return false;
        }

        IReadOnlyList<AppCode> secrets;
        try
        {
            secrets = secretProvider.GetValidationSecrets();
        }
        catch (NotificationConditionSecretNotFoundException ex)
        {
            logger.LogError(ex, "Cannot validate notification condition code without validation secrets");
            activity?.Errored(ex);
            return false;
        }

        JsonWebTokenHandler handler = new();

        // Read secret_id from token without validation to find the right secret
        JsonWebToken jwt;
        try
        {
            jwt = handler.ReadJsonWebToken(code);
        }
        catch (Exception)
        {
            logger.LogWarning("Notification condition code validation failed: could not read token");
            return false;
        }

        // GetClaim throws when the claim is missing. A token without it is signed with the first secret.
        string? secretId = jwt.TryGetClaim(JwtClaimTypes.AppCode.SecretId, out var secretIdClaim)
            ? secretIdClaim.Value
            : null;
        AppCode? appCode = secretId is not null
            ? secrets.FirstOrDefault(s => s.Id == secretId)
            : secrets.FirstOrDefault();

        if (appCode is null)
        {
            logger.LogWarning(
                "Notification condition code validation failed: unknown secret for instance {altinn.instance.guid}",
                instanceGuid
            );
            return false;
        }

        SymmetricSecurityKey key = new(Encoding.UTF8.GetBytes(appCode.Code));
        TokenValidationResult result = await handler.ValidateTokenAsync(
            code,
            new TokenValidationParameters
            {
                ValidateIssuerSigningKey = true,
                IssuerSigningKey = key,
                ValidateIssuer = false,
                ValidateAudience = false,
                ValidateLifetime = true,
                ClockSkew = TimeSpan.FromMinutes(5),
            }
        );

        if (!result.IsValid)
        {
            logger.LogWarning(
                "Notification condition code validation failed: token is invalid for instance {altinn.instance.guid}",
                instanceGuid
            );
            return false;
        }

        bool jtiMatches =
            result.Claims.TryGetValue(JwtClaimTypes.JwtId, out object? jti)
            && jti?.ToString() == instanceGuid.ToString();

        if (!jtiMatches)
        {
            logger.LogWarning(
                "Notification condition code validation failed: token does not match instance {altinn.instance.guid}",
                instanceGuid
            );
            return false;
        }

        return true;
    }
}
