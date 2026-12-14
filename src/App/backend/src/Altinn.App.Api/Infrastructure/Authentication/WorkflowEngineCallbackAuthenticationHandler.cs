using System.Globalization;
using System.Net.Http.Headers;
using System.Security.Claims;
using System.Text.Encodings.Web;
using Altinn.App.Core.Constants;
using Altinn.App.Core.Internal.WorkflowEngine.Authentication;
using Altinn.App.Core.Internal.WorkflowEngine.Models.AppCommand;
using AltinnCore.Authentication.Constants;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.Options;

namespace Altinn.App.Api.Infrastructure.Authentication;

/// <summary>
/// Authenticates workflow engine callbacks. The engine replays a JWT (minted by the app at enqueue time)
/// in the <c>Authorization: Bearer</c> header. The token is validated against the app's
/// <c>WorkflowEngineCallback</c> codes and must be bound to the instance in the route.
/// </summary>
/// <remarks>
/// The callback token shares the <c>Authorization</c> header with platform tokens, so the engine and the
/// default cookie/bearer scheme would otherwise conflict. A selector policy scheme
/// (<see cref="WorkflowEngineCallbackDefaults.SelectorScheme"/>) forwards callback requests to this scheme
/// and all other requests to the JwtCookie scheme, based on <see cref="IsCallbackRequest"/>.
/// </remarks>
internal sealed class WorkflowEngineCallbackAuthenticationHandler : AuthenticationHandler<AuthenticationSchemeOptions>
{
    private readonly IWorkflowCallbackTokenValidator _validator;

    public WorkflowEngineCallbackAuthenticationHandler(
        IOptionsMonitor<AuthenticationSchemeOptions> options,
        ILoggerFactory logger,
        UrlEncoder encoder,
        IWorkflowCallbackTokenValidator validator
    )
        : base(options, logger, encoder)
    {
        _validator = validator;
    }

    /// <summary>
    /// Determines whether the matched <paramref name="endpoint"/> authenticates via this callback scheme, by
    /// inspecting its authorization metadata. Used by the selector scheme to forward only callback requests to
    /// this handler.
    /// </summary>
    public static bool IsCallbackRequest(Endpoint? endpoint) =>
        endpoint?.Metadata.GetOrderedMetadata<IAuthorizeData>().Any(HasCallbackScheme) is true;

    private static bool HasCallbackScheme(IAuthorizeData data) =>
        data.AuthenticationSchemes is { } schemes
        && schemes
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Contains(WorkflowEngineCallbackDefaults.AuthenticationScheme, StringComparer.Ordinal);

    protected override async Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        if (
            !AuthenticationHeaderValue.TryParse(Request.Headers.Authorization, out AuthenticationHeaderValue? header)
            || !AuthorizationSchemes.Bearer.Equals(header.Scheme, StringComparison.OrdinalIgnoreCase)
            || string.IsNullOrWhiteSpace(header.Parameter)
        )
        {
            // No bearer token: let the pipeline treat this as unauthenticated (401).
            return AuthenticateResult.NoResult();
        }

        string token = header.Parameter;

        // The token is bound to the instance via its jti claim and to the commands it may call; verify both
        // against the route.
        if (
            Request.RouteValues.TryGetValue("instanceGuid", out object? routeValue) is false
            || Guid.TryParse(routeValue?.ToString(), out Guid instanceGuid) is false
        )
        {
            return AuthenticateResult.Fail("Could not resolve instanceGuid from the request route.");
        }

        if (
            Request.RouteValues.TryGetValue("commandKey", out object? commandKeyValue) is false
            || commandKeyValue?.ToString() is not { Length: > 0 } commandKey
        )
        {
            return AuthenticateResult.Fail("Could not resolve commandKey from the request route.");
        }

        if (await _validator.ValidateToken(token, instanceGuid, commandKey) is not { } validated)
        {
            return AuthenticateResult.Fail("Invalid workflow engine callback token.");
        }

        var ticket = new AuthenticationTicket(
            CreatePrincipal(instanceGuid, validated.Actor),
            WorkflowEngineCallbackDefaults.AuthenticationScheme
        );
        return AuthenticateResult.Success(ticket);
    }

    /// <summary>The principal of a callback bound to <paramref name="instanceGuid"/> that acts for <paramref name="actor"/>.</summary>
    internal static ClaimsPrincipal CreatePrincipal(Guid instanceGuid, Actor actor)
    {
        var claims = new List<Claim>
        {
            new(JwtClaimTypes.JwtId, instanceGuid.ToString()),
            new(JwtClaimTypes.WorkflowCallback.Actor, WorkflowCallbackActorClaim.Serialize(actor)),
        };
        claims.AddRange(UserClaims(actor));
        return new ClaimsPrincipal(new ClaimsIdentity(claims, WorkflowEngineCallbackDefaults.AuthenticationScheme));
    }

    /// <summary>
    /// The Altinn claims of the user a callback acts for, so that app code that reads the user from
    /// <see cref="HttpContext.User"/>, such as with <c>GetUserIdAsInt()</c>, finds them during the callback as it did in
    /// the user's own request in v8. The identity keeps the callback scheme as its authentication type, so
    /// <c>IAuthenticationContext</c> still sees the callback and acts as the app on the user's behalf.
    /// </summary>
    private static IEnumerable<Claim> UserClaims(Actor actor)
    {
        if (actor.UserId is not { } userId)
            yield break;

        yield return new Claim(AltinnCoreClaimTypes.UserId, userId.ToString(CultureInfo.InvariantCulture));
        if (actor.AuthenticationLevel is { } authenticationLevel)
        {
            yield return new Claim(
                AltinnCoreClaimTypes.AuthenticationLevel,
                authenticationLevel.ToString(CultureInfo.InvariantCulture)
            );
        }
    }
}
