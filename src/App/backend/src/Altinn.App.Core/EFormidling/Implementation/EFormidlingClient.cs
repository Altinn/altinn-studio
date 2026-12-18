using System.Diagnostics;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Altinn.App.Core.Constants;
using Altinn.App.Core.EFormidling.Configuration;
using Altinn.App.Core.EFormidling.Interface;
using Altinn.App.Core.EFormidling.Models;
using Altinn.App.Core.EFormidling.Models.SBD;
using Altinn.App.Core.Exceptions;
using Altinn.App.Core.Features;
using Altinn.App.Core.Helpers;
using Altinn.App.Core.Internal.Auth;
using Altinn.App.Core.Models;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Altinn.App.Core.EFormidling.Implementation;

/// <summary>
/// Talks to the eFormidling integrasjonspunkt over HTTP. Internal because an app replaces the shipment
/// by implementing <see cref="IEFormidlingService"/>, not by substituting the transport.
/// </summary>
internal sealed class EFormidlingClient : IEFormidlingClient
{
    /// <summary>
    /// Every model property carries an explicit <c>JsonPropertyName</c>, so the naming policy never
    /// applies; web defaults are used for the case-insensitive reads, since the integrasjonspunkt's
    /// casing is not part of any contract we hold it to.
    /// </summary>
    private static readonly JsonSerializerOptions _jsonOptions = new(JsonSerializerDefaults.Web);

    private readonly HttpClient _client;
    private readonly string? _baseUrl;
    private readonly IAuthenticationTokenResolver _tokenResolver;
    private readonly Telemetry? _telemetry;

    public EFormidlingClient(HttpClient httpClient, IServiceProvider serviceProvider)
    {
        ArgumentNullException.ThrowIfNull(httpClient);

        _tokenResolver = serviceProvider.GetRequiredService<IAuthenticationTokenResolver>();
        _telemetry = serviceProvider.GetService<Telemetry>();

        _baseUrl = serviceProvider.GetRequiredService<IOptions<EFormidlingClientSettings>>().Value.BaseUrl;

        httpClient.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        _client = httpClient;
    }

    /// <summary>
    /// The address of <paramref name="requestUri"/> under the integrasjonspunkt's base address. The base address is
    /// read when a request is made, not when the client is created, so an app whose eFormidling task is turned off
    /// for the environment starts without one.
    /// </summary>
    private Uri ResolveRequestUri(string requestUri) => new(ResolveBaseAddress(_baseUrl), requestUri);

    /// <summary>
    /// A base address without a trailing slash silently drops its last path segment from every relative
    /// request, so the slash is appended rather than left to surprise whoever configured it.
    /// </summary>
    private static Uri ResolveBaseAddress(string? baseUrl)
    {
        if (string.IsNullOrWhiteSpace(baseUrl))
        {
            throw new ConfigurationException(
                "eFormidling is registered but EFormidlingClientSettings.BaseUrl is not configured. "
                    + "Set it in the EFormidlingClientSettings configuration section, or through "
                    + "AddEFormidling().WithMetadata<T>().WithConfig(...)."
            );
        }

        string normalized = baseUrl.EndsWith('/') ? baseUrl : baseUrl + "/";
        if (!Uri.TryCreate(normalized, UriKind.Absolute, out Uri? baseAddress))
        {
            throw new ConfigurationException(
                $"EFormidlingClientSettings.BaseUrl is not a valid absolute URL: '{baseUrl}'."
            );
        }

        return baseAddress;
    }

    /// <inheritdoc/>
    public async Task<StandardBusinessDocument> CreateMessage(
        StandardBusinessDocument sbd,
        CancellationToken cancellationToken = default
    )
    {
        ArgumentNullException.ThrowIfNull(sbd);
        using Activity? activity = _telemetry?.StartEFormidlingCreateMessageActivity();

        string json = JsonSerializer.Serialize(sbd, _jsonOptions);
        using var content = new StringContent(json, Encoding.UTF8, "application/json");

        using HttpRequestMessage request = await CreateAppRequest(
            HttpMethod.Post,
            "messages/out",
            content,
            cancellationToken
        );
        using HttpResponseMessage response = await _client.SendAsync(request, cancellationToken);
        await EnsureSuccess(response, "create eFormidling message", cancellationToken);

        return await ReadJson<StandardBusinessDocument>(response, cancellationToken);
    }

    /// <inheritdoc/>
    public async Task UploadAttachment(
        Stream attachment,
        string messageId,
        string filename,
        CancellationToken cancellationToken = default
    )
    {
        ArgumentNullException.ThrowIfNull(attachment);
        ArgumentException.ThrowIfNullOrWhiteSpace(messageId);
        ArgumentException.ThrowIfNullOrWhiteSpace(filename);
        using Activity? activity = _telemetry?.StartEFormidlingUploadAttachmentActivity();

        using var content = new StreamContent(attachment);
        content.Headers.ContentDisposition = new ContentDispositionHeaderValue("attachment")
        {
            Name = "attachment",
            FileName = filename,
            FileNameStar = filename,
        };
        content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");

        string requestUri = $"messages/out/{Uri.EscapeDataString(messageId)}?title={Uri.EscapeDataString(filename)}";
        using HttpRequestMessage request = await CreateAppRequest(
            HttpMethod.Put,
            requestUri,
            content,
            cancellationToken
        );
        using HttpResponseMessage response = await _client.SendAsync(request, cancellationToken);
        await EnsureSuccess(response, $"upload eFormidling attachment '{filename}'", cancellationToken);
    }

    /// <inheritdoc/>
    public async Task SendMessage(string messageId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(messageId);
        using Activity? activity = _telemetry?.StartEFormidlingSendMessageActivity();

        using HttpRequestMessage request = await CreateAppRequest(
            HttpMethod.Post,
            $"messages/out/{Uri.EscapeDataString(messageId)}",
            content: null,
            cancellationToken
        );
        using HttpResponseMessage response = await _client.SendAsync(request, cancellationToken);
        await EnsureSuccess(response, "send eFormidling message", cancellationToken);
    }

    /// <inheritdoc/>
    public async Task<Statuses> GetMessageStatusById(string messageId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(messageId);
        using Activity? activity = _telemetry?.StartEFormidlingGetMessageStatusActivity();

        using var request = new HttpRequestMessage(
            HttpMethod.Get,
            ResolveRequestUri($"statuses?messageId={Uri.EscapeDataString(messageId)}")
        );
        using HttpResponseMessage response = await _client.SendAsync(request, cancellationToken);
        await EnsureSuccess(response, "read eFormidling message status", cancellationToken);

        return await ReadJson<Statuses>(response, cancellationToken);
    }

    /// <summary>
    /// An operation on the shipment, with a service owner token as the bearer.
    /// </summary>
    /// <remarks>
    /// The gateway takes the app's platform access token in <c>AltinnIntegrationPointToken</c> as the subject of an
    /// RFC 7662 introspection call to Altinn Authentication, and authenticates <em>that call</em> with whatever
    /// arrives in <c>Authorization</c>. The platform proxy adds the access token and the subscription key, so an
    /// absent or unacceptable <c>Authorization</c> is what fails the introspection, which the gateway reports as
    /// "requires a valid integration point access token", naming the header that was fine.
    /// <para>
    /// So the bearer has to be a token introspection accepts, which is why this resolves a service
    /// owner token rather than the current user's. A shipment runs from a workflow-engine callback,
    /// where there is no user to borrow one from.
    /// </para>
    /// </remarks>
    private async Task<HttpRequestMessage> CreateAppRequest(
        HttpMethod method,
        string requestUri,
        HttpContent? content,
        CancellationToken cancellationToken
    )
    {
        var request = new HttpRequestMessage(method, ResolveRequestUri(requestUri)) { Content = content };

        JwtToken serviceOwnerToken = await _tokenResolver.GetAccessToken(
            AuthenticationMethod.ServiceOwner(),
            cancellationToken
        );

        request.Headers.Authorization = new AuthenticationHeaderValue(
            AuthorizationSchemes.Bearer,
            serviceOwnerToken.Value
        );

        return request;
    }

    private static async Task EnsureSuccess(
        HttpResponseMessage response,
        string operation,
        CancellationToken cancellationToken
    )
    {
        if (response.IsSuccessStatusCode)
        {
            return;
        }

        throw await PlatformHttpException.Create(
            response,
            $"The eFormidling integrasjonspunkt returned {(int)response.StatusCode} "
                + $"{response.StatusCode} for: {operation}.",
            cancellationToken: cancellationToken
        );
    }

    private static async Task<T> ReadJson<T>(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        Stream body = await response.Content.ReadAsStreamAsync(cancellationToken);
        await using (body.ConfigureAwait(false))
        {
            T? value = await JsonSerializer.DeserializeAsync<T>(body, _jsonOptions, cancellationToken);
            return value
                ?? throw new JsonException(
                    $"The eFormidling integrasjonspunkt returned an empty or malformed {typeof(T).Name} response."
                );
        }
    }
}
