using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Altinn.App.Core.Configuration;
using Altinn.App.Core.Constants;
using Altinn.App.Core.Extensions;
using Altinn.App.Core.Features;
using Altinn.App.Core.Helpers;
using Altinn.App.Core.Internal.App;
using Altinn.App.Core.Internal.Auth;
using Altinn.App.Core.Internal.Registers;
using Altinn.App.Core.Models;
using Altinn.Common.AccessTokenClient.Services;
using Altinn.Platform.Register.Models;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Altinn.App.Core.Infrastructure.Clients.Register;

/// <summary>
/// A client for retrieving register data from Altinn Platform.
/// </summary>
internal sealed class AltinnPartyClient : IAltinnPartyClient
{
    private readonly ILogger _logger;
    private readonly HttpClient _client;
    private readonly IServiceProvider _serviceProvider;
    private readonly IAppMetadata _appMetadata;
    private readonly IAccessTokenGenerator _accessTokenGenerator;
    private readonly Telemetry? _telemetry;

    private readonly AuthenticationMethod _defaultAuthenticationMethod = StorageAuthenticationMethod.CurrentUser();

    // Resolved lazily to avoid circular dependency:
    // AltinnPartyClient → IAuthenticationTokenResolver → AuthenticationContext → IAltinnPartyClient
    private IAuthenticationTokenResolver? _authTokenResolver;

    private IAuthenticationTokenResolver GetAuthTokenResolver() =>
        _authTokenResolver ??= _serviceProvider.GetRequiredService<IAuthenticationTokenResolver>();

    /// <summary>
    /// Initializes a new instance of the <see cref="AltinnPartyClient"/> class
    /// </summary>
    /// <param name="httpClient">The http client</param>
    /// <param name="serviceProvider">The service provider.</param>
    public AltinnPartyClient(HttpClient httpClient, IServiceProvider serviceProvider)
    {
        _serviceProvider = serviceProvider;
        _logger = serviceProvider.GetRequiredService<ILogger<AltinnPartyClient>>();
        _appMetadata = serviceProvider.GetRequiredService<IAppMetadata>();
        _accessTokenGenerator = serviceProvider.GetRequiredService<IAccessTokenGenerator>();
        _telemetry = serviceProvider.GetService<Telemetry>();

        var platformSettings = serviceProvider.GetRequiredService<IOptionsMonitor<PlatformSettings>>().CurrentValue;
        _client = httpClient;
        _client.BaseAddress = new Uri(platformSettings.ApiRegisterEndpoint);
        _client.DefaultRequestHeaders.Add(General.SubscriptionKeyHeaderName, platformSettings.SubscriptionKey);
        _client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
    }

    /// <inheritdoc/>
    public async Task<Party?> GetParty(
        int partyId,
        StorageAuthenticationMethod? authenticationMethod = null,
        CancellationToken cancellationToken = default
    )
    {
        using var activity = _telemetry?.StartGetPartyActivity(partyId);

        ApplicationMetadata application = _appMetadata.ApplicationMetadata;
        string endpointUrl = $"parties/{partyId}";
        JwtToken token = await GetAuthTokenResolver()
            .GetAccessToken(authenticationMethod ?? _defaultAuthenticationMethod, cancellationToken);

        using HttpResponseMessage response = await _client.GetAsync(
            token,
            endpointUrl,
            _accessTokenGenerator.GenerateAccessToken(application.Org, application.AppIdentifier.App),
            cancellationToken
        );

        Party? party = response.StatusCode switch
        {
            HttpStatusCode.OK => await JsonSerializerPermissive.Deserialize<Party>(response.Content, cancellationToken),
            // Register's "no such party" answers: 401 for user tokens (which deliberately also
            // covers "not yours"), 404 for service owner tokens, 400 for an id that can't be a party.
            HttpStatusCode.Unauthorized or HttpStatusCode.NotFound or HttpStatusCode.BadRequest => null,
            _ => throw await PlatformHttpException.Create(response, cancellationToken),
        };

        if (party is null)
        {
            _logger.LogWarning(
                "Register has no party {PartyId} for this caller, answered {StatusCode}",
                partyId,
                response.StatusCode
            );
        }

        return party;
    }

    /// <inheritdoc/>
    public async Task<Party> LookupParty(
        PartyLookup partyLookup,
        StorageAuthenticationMethod? authenticationMethod = null,
        CancellationToken cancellationToken = default
    )
    {
        using var activity = _telemetry?.StartLookupPartyActivity();

        ApplicationMetadata application = _appMetadata.ApplicationMetadata;
        string endpointUrl = "parties/lookup";
        JwtToken token = await GetAuthTokenResolver()
            .GetAccessToken(authenticationMethod ?? _defaultAuthenticationMethod, cancellationToken);

        using StringContent content = new(JsonSerializerPermissive.Serialize(partyLookup));
        content.Headers.ContentType = MediaTypeHeaderValue.Parse("application/json");
        using HttpResponseMessage response = await _client.PostAsync(
            token,
            endpointUrl,
            content,
            _accessTokenGenerator.GenerateAccessToken(application.Org, application.AppIdentifier.App),
            cancellationToken
        );

        if (response.StatusCode == HttpStatusCode.OK)
        {
            return await JsonSerializerPermissive.Deserialize<Party>(response.Content, cancellationToken);
        }

        _logger.LogError(
            "Looking up a party by {LookupKey} failed with status code {StatusCode}",
            partyLookup.Ssn is null ? "organization number" : "national identity number",
            response.StatusCode
        );

        throw await PlatformHttpException.Create(response, cancellationToken);
    }

    /// <inheritdoc/>
    public async Task<int?> GetPartyIdByUrn(string urn, CancellationToken cancellationToken = default)
    {
        using var activity = _telemetry?.StartLookupPartyActivity();
        string endpointUrl = "apps/parties/query?fields=id,user.id";
        var query = new { data = new string[] { urn } };
        using var content = new StringContent(JsonSerializer.Serialize(query));
        content.Headers.ContentType = MediaTypeHeaderValue.Parse("application/json");
        ApplicationMetadata application = _appMetadata.ApplicationMetadata;

        JwtToken token = await GetAuthTokenResolver().GetAccessToken(_defaultAuthenticationMethod, cancellationToken);

        using HttpResponseMessage response = await _client.PostAsync(
            token,
            endpointUrl,
            content,
            _accessTokenGenerator.GenerateAccessToken(application.Org, application.AppIdentifier.App),
            cancellationToken
        );
        if (response.StatusCode != HttpStatusCode.OK)
        {
            _logger.LogError(
                "Getting the party ID by a URN of type {UrnType} failed with status code {StatusCode}",
                UrnType(urn),
                response.StatusCode
            );
            throw await PlatformHttpException.Create(response, cancellationToken);
        }

        using var responseDocument = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(cancellationToken));
        var listResponse = responseDocument.RootElement.GetProperty("data");
        if (listResponse.GetArrayLength() == 0)
        {
            return null;
        }
        if (listResponse.GetArrayLength() > 1)
        {
            throw new InvalidOperationException($"Multiple parties found for a URN of type {UrnType(urn)}");
        }

        var partyId = listResponse[0].GetProperty("partyId").GetInt32();
        return partyId;
    }

    /// <inheritdoc/>
    public async Task<Guid?> GetPartyUuidByUrn(string urn, CancellationToken cancellationToken = default)
    {
        using var activity = _telemetry?.StartLookupPartyActivity();
        string endpointUrl = "access-management/parties/query";
        var query = new { data = new string[] { urn } };
        using var content = new StringContent(JsonSerializer.Serialize(query));
        content.Headers.ContentType = MediaTypeHeaderValue.Parse("application/json");
        ApplicationMetadata application = _appMetadata.ApplicationMetadata;

        JwtToken token = await GetAuthTokenResolver().GetAccessToken(_defaultAuthenticationMethod, cancellationToken);

        using HttpResponseMessage response = await _client.PostAsync(
            token,
            endpointUrl,
            content,
            _accessTokenGenerator.GenerateAccessToken(application.Org, application.AppIdentifier.App),
            cancellationToken
        );
        if (response.StatusCode != HttpStatusCode.OK)
        {
            _logger.LogError(
                "Getting the party UUID by a URN of type {UrnType} failed with status code {StatusCode}",
                UrnType(urn),
                response.StatusCode
            );
            throw await PlatformHttpException.Create(response, cancellationToken);
        }

        using var responseDocument = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(cancellationToken));
        var listResponse = responseDocument.RootElement.GetProperty("data");
        if (listResponse.GetArrayLength() == 0)
        {
            return null;
        }
        if (listResponse.GetArrayLength() > 1)
        {
            throw new InvalidOperationException($"Multiple parties found for a URN of type {UrnType(urn)}");
        }

        var partyUuid = listResponse[0].GetProperty("partyUuid").GetGuid();
        return partyUuid;
    }

    /// <summary>
    /// The URN without its value, such as <c>urn:altinn:person:identifier-no</c>. The value can be a national identity
    /// number or an email address, which never go in telemetry.
    /// </summary>
    internal static string UrnType(string urn)
    {
        int lastSeparator = urn.LastIndexOf(':');
        return lastSeparator > 0 ? urn[..lastSeparator] : "unknown";
    }
}
