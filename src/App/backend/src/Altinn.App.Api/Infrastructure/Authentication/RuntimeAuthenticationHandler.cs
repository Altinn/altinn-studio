using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Text.Encodings.Web;
using Altinn.App.Core.Features.Auth;
using Altinn.App.Core.Internal.Auth;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;

namespace Altinn.App.Api.Infrastructure.Authentication;

/// <summary>
/// Authenticates a request with the token Altinn Authentication issued to the user or system that calls the app. The
/// token is the bearer token of the <c>Authorization</c> header, or else the one in the runtime cookie, also when the
/// browser got the cookie in chunks. A token is valid when Altinn Authentication signed it, as its OpenID configuration
/// says, and it has not expired. The handler keeps the valid token on the request, where
/// <see cref="IAuthenticationContext"/> and the token forwarded to the platform read it, so all three name the same
/// caller.
/// </summary>
/// <remarks>
/// It reads the claims as <see cref="JwtSecurityTokenHandler"/> does, mapping short claim types such as <c>sub</c> to
/// the long ones of <see cref="ClaimTypes"/>, since app code reads the principal by those.
/// </remarks>
internal sealed class RuntimeAuthenticationHandler(
    IOptionsMonitor<RuntimeAuthenticationOptions> options,
    ILoggerFactory logger,
    UrlEncoder encoder
) : AuthenticationHandler<RuntimeAuthenticationOptions>(options, logger, encoder)
{
    protected override async Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        string? token = Token();
        if (string.IsNullOrEmpty(token))
            return AuthenticateResult.NoResult();

        var handler = new JwtSecurityTokenHandler();
        if (!handler.CanReadToken(token))
            return AuthenticateResult.Fail("The token is not a JWT.");

        TokenValidationParameters parameters = Options.TokenValidationParameters.Clone();
        if (Options.ConfigurationManager is { } configurationManager)
        {
            OpenIdConnectConfiguration configuration = await configurationManager.GetConfigurationAsync(
                Context.RequestAborted
            );
            parameters.ValidIssuers = [.. parameters.ValidIssuers ?? [], configuration.Issuer];
            parameters.IssuerSigningKeys = [.. parameters.IssuerSigningKeys ?? [], .. configuration.SigningKeys];
        }

        try
        {
            ClaimsPrincipal principal = handler.ValidateToken(token, parameters, out _);
            Logger.LogDebug("Validated the token.");
            RequestToken.SetValidated(Context, token);
            return AuthenticateResult.Success(new AuthenticationTicket(principal, Scheme.Name));
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            Logger.LogInformation("Failed to validate the token.");
            if (
                exception is SecurityTokenSignatureKeyNotFoundException
                && Options.RefreshOnIssuerKeyNotFound
                && Options.ConfigurationManager is { } manager
            )
                manager.RequestRefresh();

            return AuthenticateResult.Fail(exception);
        }
    }

    private string? Token()
    {
        if (RequestToken.Bearer(Request.Headers.Authorization.ToString()) is { Length: > 0 } bearer)
            return bearer;

        return Options.CookieManager.GetRequestCookie(Context, Options.CookieName);
    }
}
