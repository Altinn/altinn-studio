using System.Text.Json;
using System.Text.Json.Nodes;

using Altinn.Studio.EnvTopology;

using LocalTest.Configuration;

using Microsoft.Extensions.Options;

namespace LocalTest.Notifications.LocalTestNotifications;

/// <summary>
/// Asks an app whether a notification should still go out, at the send condition URL the app gave with the order,
/// and reads the answer the way Notifications does. Whoever places an order chooses that URL, so the request goes to
/// Localtest's own address and on through the route of a running app, as the app's other requests do. The URL picks
/// only the app and the path. A redirect is not followed.
/// </summary>
public sealed class LocalSendConditionClient(
    IHttpClientFactory httpClientFactory,
    BoundTopologyIndexAccessor topology,
    IOptions<GeneralSettings> generalSettings,
    ILogger<LocalSendConditionClient> logger
)
{
    /// <summary>The HTTP client the send condition is checked with, registered without redirects.</summary>
    public const string HttpClientName = nameof(LocalSendConditionClient);

    /// <summary>
    /// The app's answer: whether to send. <c>null</c> when there is none: the URL is not a running app's, the call
    /// failed, or the response is not a success with a <c>sendNotification</c> flag.
    /// </summary>
    public async Task<bool?> ShouldSend(Uri endpoint, CancellationToken cancellationToken = default)
    {
        // The query holds the token the app checks, which is not for the log.
        string where = endpoint.GetLeftPart(UriPartial.Path);
        if (topology.Current.MatchRequest(endpoint.Host, endpoint.AbsolutePath)?.Route is not { Component: "app", Enabled: true })
        {
            logger.LogWarning("The send condition at {Endpoint} was not asked: it is not a running app's", where);
            return null;
        }

        try
        {
            using var request = new HttpRequestMessage(
                HttpMethod.Get,
                new Uri(new Uri(generalSettings.Value.GetPlatformEndpoint), endpoint.PathAndQuery)
            );
            request.Headers.Host = endpoint.Authority;
            using HttpClient client = httpClientFactory.CreateClient(HttpClientName);
            using HttpResponseMessage response = await client.SendAsync(request, cancellationToken);
            string body = await response.Content.ReadAsStringAsync(cancellationToken);
            if (
                response.IsSuccessStatusCode
                && JsonNode.Parse(body) is JsonObject answer
                && answer["sendNotification"] is JsonValue flag
                && flag.TryGetValue(out bool send)
            )
            {
                logger.LogInformation("The send condition at {Endpoint} says {Send}", where, send ? "send" : "do not send");
                return send;
            }

            logger.LogWarning(
                "The send condition at {Endpoint} gave no answer: {StatusCode} {Body}",
                where,
                (int)response.StatusCode,
                body.Length > 200 ? body[..200] : body
            );
        }
        catch (Exception e)
            when (e is HttpRequestException or JsonException
                || e is TaskCanceledException && !cancellationToken.IsCancellationRequested
            )
        {
            logger.LogWarning(e, "The send condition at {Endpoint} could not be checked", where);
        }

        return null;
    }
}
