using System.Text;
using Altinn.App.Core.Constants;
using Altinn.App.Core.Infrastructure.Clients.Secrets;
using Altinn.App.Core.Internal.WorkflowEngine.Models.AppCommand;
using Microsoft.Extensions.Logging;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace Altinn.App.Core.Internal.WorkflowEngine.Authentication;

/// <summary>
/// Validates the JWT replayed by the workflow engine on callbacks.
/// </summary>
internal interface IWorkflowCallbackTokenValidator
{
    /// <summary>
    /// Validates that <paramref name="token"/> is a JWT signed with a currently accepted
    /// <c>WorkflowEngineCallback</c> code, issued for <paramref name="instanceGuid"/>, and authorizing
    /// <paramref name="commandKey"/>. Returns <c>null</c> when it is not.
    /// </summary>
    Task<ValidatedWorkflowCallbackToken?> ValidateToken(string? token, Guid instanceGuid, string commandKey);
}

/// <summary>
/// A callback token that passed validation.
/// </summary>
/// <param name="Actor">The actor the token was minted for.</param>
internal sealed record ValidatedWorkflowCallbackToken(Actor Actor);

/// <inheritdoc />
internal sealed class WorkflowCallbackTokenValidator : IWorkflowCallbackTokenValidator
{
    private static readonly TimeSpan _clockSkew = TimeSpan.FromMinutes(5);

    private readonly TimeProvider _timeProvider;
    private readonly IWorkflowCallbackSecretProvider _secretProvider;
    private readonly ILogger<WorkflowCallbackTokenValidator> _logger;

    public WorkflowCallbackTokenValidator(
        IWorkflowCallbackSecretProvider secretProvider,
        ILogger<WorkflowCallbackTokenValidator> logger,
        TimeProvider? timeProvider = null
    )
    {
        _timeProvider = timeProvider ?? TimeProvider.System;
        _logger = logger;
        _secretProvider = secretProvider;
    }

    public async Task<ValidatedWorkflowCallbackToken?> ValidateToken(
        string? token,
        Guid instanceGuid,
        string commandKey
    )
    {
        if (string.IsNullOrWhiteSpace(token))
        {
            _logger.LogWarning("Workflow callback token validation failed: no token provided.");
            return null;
        }

        IReadOnlyList<AppCode> secrets;
        try
        {
            secrets = _secretProvider.GetValidationSecrets();
        }
        catch (WorkflowCallbackSecretNotFoundException ex)
        {
            _logger.LogWarning(ex, "Workflow callback token validation failed - secrets not found.");
            return null;
        }

        JsonWebTokenHandler handler = new();

        // Read secret_id from the token without validation to find the right secret (supports rotation).
        JsonWebToken jwt;
        try
        {
            jwt = handler.ReadJsonWebToken(token);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Workflow callback token validation failed: could not read token.");
            return null;
        }

        if (!jwt.TryGetClaim(JwtClaimTypes.AppCode.SecretId, out var secretIdClaim))
        {
            _logger.LogWarning(
                "Workflow callback token validation failed: token has no secret_id claim for instance {altinn.instance.guid}.",
                instanceGuid
            );
            return null;
        }

        string secretId = secretIdClaim.Value;
        AppCode? appCode = secrets.FirstOrDefault(s => s.Id == secretId);
        if (appCode is null)
        {
            _logger.LogWarning(
                "Workflow callback token validation failed: no secret found for secret_id {altinn.process.callback.token.secret_id} for instance {altinn.instance.guid}.",
                secretId,
                instanceGuid
            );
            return null;
        }

        // Reject codes that are themselves expired (with the same clock skew applied to token lifetime).
        // Token expiry is bound to the signing code's expiry, so a legitimate token from an expired code is
        // already expired; this additionally blocks forged tokens (future exp) minted from a leaked code that
        // is still mounted but past its expiry, so code expiry remains a meaningful security boundary.
        if (_timeProvider.GetUtcNow() > appCode.ExpiresAt + _clockSkew)
        {
            _logger.LogWarning(
                "Workflow callback token validation failed: secret {altinn.process.callback.token.secret_id} is expired for instance {altinn.instance.guid}.",
                secretId,
                instanceGuid
            );
            return null;
        }

        SymmetricSecurityKey key = new(Encoding.UTF8.GetBytes(appCode.Code));
        TokenValidationResult result = await handler.ValidateTokenAsync(
            token,
            new TokenValidationParameters
            {
                ValidateIssuerSigningKey = true,
                IssuerSigningKey = key,
                ValidAlgorithms = [SecurityAlgorithms.HmacSha256],
                ValidateIssuer = false,
                ValidateAudience = false,
                ValidateLifetime = true,
                LifetimeValidator = TokenLifetimeValidator,
            }
        );

        if (!result.IsValid)
        {
            _logger.LogWarning(
                result.Exception,
                "Workflow callback token validation failed: token is invalid for instance {altinn.instance.guid}.",
                instanceGuid
            );
            return null;
        }

        bool jtiMatches =
            result.Claims.TryGetValue(JwtClaimTypes.JwtId, out object? jti)
            && jti?.ToString() == instanceGuid.ToString();

        if (!jtiMatches)
        {
            _logger.LogWarning(
                "Workflow callback token validation failed: jti claim {altinn.process.callback.token.jti} does not match instance {altinn.instance.guid}.",
                jti,
                instanceGuid
            );
            return null;
        }

        var validatedJwt = (JsonWebToken)result.SecurityToken;
        if (
            !validatedJwt.TryGetPayloadValue(JwtClaimTypes.WorkflowCallback.Commands, out string[]? commandKeys)
            || commandKeys?.Contains(commandKey, StringComparer.Ordinal) is not true
        )
        {
            _logger.LogWarning(
                "Workflow callback token validation failed: command {altinn.process.callback.command} is not authorized by the token for instance {altinn.instance.guid}.",
                commandKey,
                instanceGuid
            );
            return null;
        }

        validatedJwt.TryGetPayloadValue(JwtClaimTypes.WorkflowCallback.Actor, out string? actorClaim);
        if (WorkflowCallbackActorClaim.Deserialize(actorClaim) is not { } actor)
        {
            _logger.LogWarning(
                "Workflow callback token validation failed: token has no valid actor for instance {altinn.instance.guid}.",
                instanceGuid
            );
            return null;
        }

        return new ValidatedWorkflowCallbackToken(actor);
    }

    /// <summary>
    /// Validates the token lifetime against the injected <see cref="TimeProvider"/>, applying the same
    /// clock skew the default validator would. Tokens without an expiry are rejected.
    /// </summary>
    private bool TokenLifetimeValidator(
        DateTime? notBefore,
        DateTime? expires,
        SecurityToken securityToken,
        TokenValidationParameters validationParameters
    )
    {
        if (expires is null)
            return false;

        DateTime now = _timeProvider.GetUtcNow().UtcDateTime;

        if (now > expires.Value + _clockSkew)
            return false;

        if (notBefore is not null && now < notBefore.Value - _clockSkew)
            return false;

        return true;
    }
}
