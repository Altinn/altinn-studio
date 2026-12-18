using System.Diagnostics;
using System.Globalization;
using System.Net.Http.Headers;
using System.Text;
using Altinn.App.Core.Configuration;
using Altinn.App.Core.Constants;
using Altinn.App.Core.Extensions;
using Altinn.App.Core.Features;
using Altinn.App.Core.Helpers;
using Altinn.App.Core.Internal.Auth;
using Altinn.App.Core.Internal.Instances;
using Altinn.App.Core.Models;
using Altinn.Platform.Storage.Interface.Models;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Newtonsoft.Json;

namespace Altinn.App.Core.Infrastructure.Clients.Storage;

/// <summary>
/// A client for handling actions on instance events in Altinn Platform.
/// </summary>
internal sealed class InstanceEventClient : IInstanceEventClient
{
    private readonly IAuthenticationTokenResolver _authenticationTokenResolver;
    private readonly HttpClient _client;
    private readonly AuthenticationMethod _defaultAuthenticationMethod = StorageAuthenticationMethod.CurrentUser();

    /// <summary>
    /// Initializes a new instance of the <see cref="InstanceEventClient"/> class.
    /// </summary>
    /// <param name="httpClient">The Http client</param>
    /// <param name="serviceProvider">The service provider.</param>
    public InstanceEventClient(HttpClient httpClient, IServiceProvider serviceProvider)
    {
        _authenticationTokenResolver = serviceProvider.GetRequiredService<IAuthenticationTokenResolver>();
        var platformSettings = serviceProvider.GetRequiredService<IOptionsMonitor<PlatformSettings>>().CurrentValue;
        httpClient.BaseAddress = new Uri(platformSettings.ApiStorageEndpoint);
        httpClient.DefaultRequestHeaders.Add(General.SubscriptionKeyHeaderName, platformSettings.SubscriptionKey);
        httpClient.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        httpClient.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/xml"));
        _client = httpClient;
    }

    /// <inheritdoc/>
    public async Task<List<InstanceEvent>> GetInstanceEvents(
        string instanceId,
        string instanceOwnerPartyId,
        string org,
        string app,
        string[] eventTypes,
        string from,
        string to,
        StorageAuthenticationMethod? authenticationMethod = null,
        CancellationToken cancellationToken = default
    )
    {
        string apiUrl = $"instances/{instanceOwnerPartyId}/{instanceId}/events";
        JwtToken token = await _authenticationTokenResolver.GetAccessToken(
            authenticationMethod ?? _defaultAuthenticationMethod,
            cancellationToken
        );

        char paramSeparator = '?';
        if (eventTypes != null)
        {
            StringBuilder bld = new StringBuilder();
            foreach (string type in eventTypes)
            {
                bld.Append(CultureInfo.InvariantCulture, $"{paramSeparator}eventTypes={type}");
                paramSeparator = '&';
            }

            apiUrl += bld.ToString();
        }

        if (!(string.IsNullOrEmpty(from) || string.IsNullOrEmpty(to)))
        {
            apiUrl += $"{paramSeparator}from={from}&to={to}";
        }

        using HttpResponseMessage response = await _client.GetAsync(
            token,
            apiUrl,
            cancellationToken: cancellationToken
        );

        if (response.IsSuccessStatusCode)
        {
            string eventData = await response.Content.ReadAsStringAsync(cancellationToken);
            InstanceEventList instanceEvents =
                JsonConvert.DeserializeObject<InstanceEventList>(eventData)
                ?? throw new JsonException("Could not deserialize InstanceEventList");

            return instanceEvents.InstanceEvents;
        }

        throw await PlatformHttpException.Create(response, cancellationToken);
    }

    /// <inheritdoc/>
    public async Task<string> SaveInstanceEvent(
        object dataToSerialize,
        string org,
        string app,
        StorageAuthenticationMethod? authenticationMethod = null,
        CancellationToken cancellationToken = default
    )
    {
        InstanceEvent instanceEvent = (InstanceEvent)dataToSerialize;
        instanceEvent.Created = DateTime.UtcNow;
        string apiUrl = $"instances/{instanceEvent.InstanceId}/events";
        JwtToken token = await _authenticationTokenResolver.GetAccessToken(
            authenticationMethod ?? _defaultAuthenticationMethod,
            cancellationToken
        );

        using HttpResponseMessage response = await _client.PostAsync(
            token,
            apiUrl,
            new StringContent(instanceEvent.ToString(), Encoding.UTF8, "application/json"),
            cancellationToken: cancellationToken
        );

        if (response.IsSuccessStatusCode)
        {
            string eventData = await response.Content.ReadAsStringAsync(cancellationToken);
            InstanceEvent result =
                JsonConvert.DeserializeObject<InstanceEvent>(eventData)
                ?? throw new Exception("Failed to deserialize instance event");
            var id = result.Id.ToString();
            Debug.Assert(id is not null, "Nullable<Guid>.ToString() never returns null");
            // ^ https://github.com/dotnet/runtime/blob/9b088ab8287a77c52ff7c4ed6fa96be6d3eb87f1/src/libraries/System.Private.CoreLib/src/System/Nullable.cs#L67
            // ^ https://github.com/dotnet/runtime/blob/9b088ab8287a77c52ff7c4ed6fa96be6d3eb87f1/src/libraries/System.Private.CoreLib/src/System/Guid.cs#L1124
            return id;
        }

        throw await PlatformHttpException.Create(response, cancellationToken);
    }
}
