using Altinn.App.Core.Configuration;
using Altinn.App.Core.Internal;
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
    private readonly IOptionsMonitor<AppSettings> _appSettings;
    private readonly IOptionsMonitor<GeneralSettings> _generalSettings;
    private readonly RuntimeEnvironment _runtimeEnvironment;

    /// <summary>
    /// Initialize a new instance of the <see cref="UserTokenProvider"/> class.
    /// </summary>
    public UserTokenProvider(
        IHttpContextAccessor httpContextAccessor,
        IOptionsMonitor<AppSettings> appSettings,
        IOptionsMonitor<GeneralSettings> generalSettings,
        RuntimeEnvironment runtimeEnvironment
    )
    {
        _httpContextAccessor = httpContextAccessor;
        _appSettings = appSettings;
        _generalSettings = generalSettings;
        _runtimeEnvironment = runtimeEnvironment;
    }

    /// <summary>
    /// The token of the caller of the current request, the one its authentication validated.
    /// </summary>
    /// <returns>The JSON Web Token of the current user.</returns>
    public string GetUserToken()
    {
        HttpContext context = _httpContextAccessor.HttpContext
            ?? throw new InvalidOperationException("No HTTP context available");
        bool isLocaltest = _runtimeEnvironment.IsLocaltestPlatform() && !_generalSettings.CurrentValue.IsTest;
        return RequestToken.Caller(context, _appSettings.CurrentValue.RuntimeCookieName, isLocaltest);
    }
}
