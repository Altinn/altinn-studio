using System.Net.Http.Headers;
using Altinn.App.Core.Configuration;
using Altinn.App.Core.Constants;
using Altinn.App.Core.Extensions;
using Altinn.App.Core.Features.Auth;
using Altinn.App.Core.Internal.Auth;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Altinn.App.Core.Infrastructure.Clients.Authentication;

/// <summary>
/// A client for authentication actions in Altinn Platform.
/// </summary>
internal sealed class AuthenticationClient : IAuthenticationClient
{
    private readonly ILogger _logger;
    private readonly HttpClient _client;
    private readonly IAuthenticationContext _authenticationContext;

    /// <summary>
    /// Initializes a new instance of the <see cref="AuthenticationClient"/> class
    /// </summary>
    /// <param name="platformSettings">The current platform settings.</param>
    /// <param name="logger">the logger</param>
    /// <param name="httpClient">A HttpClient provided by the HttpClientFactory.</param>
    /// <param name="authenticationContext">The authentication context.</param>
    public AuthenticationClient(
        IOptionsMonitor<PlatformSettings> platformSettings,
        ILogger<AuthenticationClient> logger,
        HttpClient httpClient,
        IAuthenticationContext authenticationContext
    )
    {
        _logger = logger;
        httpClient.BaseAddress = new Uri(platformSettings.CurrentValue.ApiAuthenticationEndpoint);
        httpClient.DefaultRequestHeaders.Add(
            General.SubscriptionKeyHeaderName,
            platformSettings.CurrentValue.SubscriptionKey
        );
        httpClient.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        _client = httpClient;
        _authenticationContext = authenticationContext;
    }

    /// <inheritdoc />
    public async Task<string> RefreshToken(CancellationToken cancellationToken = default)
    {
        string endpointUrl = $"refresh";
        string token = _authenticationContext.Current.Token; // TODO: check if authenticated?
        using HttpResponseMessage response = await _client.GetAsync(
            token,
            endpointUrl,
            cancellationToken: cancellationToken
        );

        if (response.StatusCode == System.Net.HttpStatusCode.OK)
        {
            string refreshedToken = await response.Content.ReadAsStringAsync(cancellationToken);
            refreshedToken = refreshedToken.Replace('"', ' ').Trim();
            return refreshedToken;
        }

        _logger.LogError($"Refreshing JwtToken failed with status code {response.StatusCode}");
        return string.Empty;
    }
}
