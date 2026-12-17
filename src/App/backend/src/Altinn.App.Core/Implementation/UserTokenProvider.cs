using Altinn.App.Core.Configuration;
using Altinn.App.Core.Internal.Auth;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Options;

namespace Altinn.App.Core.Implementation;

/// <summary>
/// Represents an implementation of <see cref="IUserTokenProvider"/> using the HttpContext to obtain
/// the JSON Web Token needed for the application to make calls to other services.
/// </summary>
internal sealed class UserTokenProvider : IUserTokenProvider
{
    private readonly IHttpContextAccessor _httpContextAccessor;
    private readonly string _jwtCookieName;

    /// <summary>
    /// Initialize a new instance of the <see cref="UserTokenProvider"/> class.
    /// </summary>
    /// <param name="httpContextAccessor">A service providing access to the http context.</param>
    /// <param name="appSettings">The application general settings.</param>
    public UserTokenProvider(IHttpContextAccessor httpContextAccessor, IOptions<AppSettings> appSettings)
    {
        _httpContextAccessor = httpContextAccessor;
        _jwtCookieName = appSettings.Value.RuntimeCookieName;
    }

    /// <summary>
    /// Get the current JSON Web Token found on the HttpContext.
    /// </summary>
    /// <returns>The JSON Web Token of the current user.</returns>
    public string GetUserToken()
    {
        HttpContext context =
            _httpContextAccessor.HttpContext ?? throw new InvalidOperationException("No HTTP context available");
        return RequestToken.Read(context, _jwtCookieName);
    }
}
