using System.Net.Http.Headers;
using System.Text.Json;
using Altinn.App.Core.Configuration;
using Altinn.App.Core.Features;
using Altinn.App.Core.Features.AccessManagement;
using Altinn.App.Core.Internal.AccessManagement.Exceptions;
using Altinn.App.Core.Internal.AccessManagement.Helpers;
using Altinn.App.Core.Internal.AccessManagement.Models;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Altinn.App.Core.Infrastructure.Clients.AccessManagement;

/// <summary>
/// Client for interacting with the Access Management API.
/// This client is responsible for delegating and revoking rights for app instances.
/// </summary>
/// <param name="logger">The logger.</param>
/// <param name="httpClient">The httpClient.</param>
/// <param name="platformSettings">The platform settings.</param>
/// <param name="telemetry">Telemetry.</param>
internal sealed class AccessManagementClient(
    ILogger<AccessManagementClient> logger,
    HttpClient httpClient,
    IOptionsMonitor<PlatformSettings> platformSettings,
    Telemetry? telemetry = null
) : IAccessManagementClient
{
    private const string ApplicationJsonMediaType = "application/json";

    /// <inheritdoc />
    public async Task<DelegationResponse> DelegateRights(
        DelegationRequest delegation,
        CancellationToken cancellationToken = default
    )
    {
        using var activity = telemetry?.StartAppInstanceDelegationActivity();

        HttpResponseMessage? httpResponseMessage = null;
        string? httpContent = null;
        try
        {
            UrlHelper urlHelper = new(platformSettings.CurrentValue);

            var uri = urlHelper.CreateInstanceDelegationUrl(delegation.ResourceId, delegation.InstanceId);
            var body = JsonSerializer.Serialize(DelegationRequest.ConvertToDto(delegation));
            logger.LogInformation(
                "Delegating rights on instance {altinn.instance.guid} to {altinn.party.uuid} from {altinn.instance.owner.party.uuid}",
                delegation.InstanceId,
                delegation.To?.Value,
                delegation.From?.Value
            );

            using HttpRequestMessage httpRequestMessage = CreateRequestMessage(uri, body);
            using (httpResponseMessage = await httpClient.SendAsync(httpRequestMessage, cancellationToken))
            {
                httpContent = await httpResponseMessage.Content.ReadAsStringAsync(cancellationToken);
                return GetResponseOrThrow(httpResponseMessage, httpContent);
            }
        }
        catch (Exception e)
        {
            throw CreateAccessManagementException(httpResponseMessage, httpContent, e);
        }
    }

    /// <inheritdoc />
    public async Task<DelegationResponse> RevokeRights(
        DelegationRequest delegation,
        CancellationToken cancellationToken = default
    )
    {
        using var activity = telemetry?.StartAppInstanceRevokeActivity();

        HttpResponseMessage? httpResponseMessage = null;
        string? httpContent = null;

        try
        {
            UrlHelper urlHelper = new(platformSettings.CurrentValue);

            var uri = urlHelper.CreateInstanceRevokeUrl(delegation.ResourceId, delegation.InstanceId);
            var body = JsonSerializer.Serialize(DelegationRequest.ConvertToDto(delegation));
            logger.LogInformation(
                "Revoking rights on instance {altinn.instance.guid} from {altinn.party.uuid}",
                delegation.InstanceId,
                delegation.To?.Value
            );

            using HttpRequestMessage httpRequestMessage = CreateRequestMessage(uri, body);
            using (httpResponseMessage = await httpClient.SendAsync(httpRequestMessage, cancellationToken))
            {
                httpContent = await httpResponseMessage.Content.ReadAsStringAsync(cancellationToken);
                return GetResponseOrThrow(httpResponseMessage, httpContent);
            }
        }
        catch (Exception e)
        {
            throw CreateAccessManagementException(httpResponseMessage, httpContent, e);
        }
    }

    private static DelegationResponse GetResponseOrThrow(HttpResponseMessage httpResponseMessage, string httpContent)
    {
        if (!httpResponseMessage.IsSuccessStatusCode)
        {
            // The response body stays out of the message. CreateAccessManagementException keeps it in ResponseBody.
            throw new HttpRequestException(
                $"Access Management API error ({(int)httpResponseMessage.StatusCode} {httpResponseMessage.ReasonPhrase})",
                null,
                httpResponseMessage.StatusCode
            );
        }
        DelegationResponse? response = JsonSerializer.Deserialize<DelegationResponse>(httpContent);
        return response ?? throw new JsonException("Couldn't deserialize access management response.");
    }

    private static HttpRequestMessage CreateRequestMessage(string uri, string body)
    {
        var httpRequestMessage = new HttpRequestMessage(HttpMethod.Post, uri)
        {
            Content = new StringContent(body, new MediaTypeHeaderValue(ApplicationJsonMediaType)),
        };
        httpRequestMessage.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue(ApplicationJsonMediaType));
        return httpRequestMessage;
    }

    private static AccessManagementRequestException CreateAccessManagementException(
        HttpResponseMessage? httpResponseMessage,
        string? httpContent,
        Exception e
    )
    {
        return e is AccessManagementRequestException exception
            ? exception
            : new AccessManagementRequestException(
                $"Something went wrong when processing the access management request.",
                null,
                httpResponseMessage?.StatusCode,
                httpContent,
                e
            );
    }
}
