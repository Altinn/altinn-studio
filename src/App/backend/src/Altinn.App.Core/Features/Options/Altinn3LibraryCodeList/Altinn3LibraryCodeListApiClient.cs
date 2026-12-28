using System.Net;
using Altinn.App.Core.Configuration;
using Altinn.App.Core.Helpers;
using Microsoft.Extensions.Options;

namespace Altinn.App.Core.Features.Options.Altinn3LibraryCodeList;

internal sealed class Altinn3LibraryCodeListApiClient : IAltinn3LibraryCodeListApiClient
{
    private readonly HttpClient _httpClient;

    public Altinn3LibraryCodeListApiClient(HttpClient httpClient, IOptionsMonitor<PlatformSettings> platformSettings)
    {
        httpClient.BaseAddress = new Uri(platformSettings.CurrentValue.Altinn3LibraryApiEndpoint);
        httpClient.Timeout = TimeSpan.FromSeconds(30);
        _httpClient = httpClient;
    }

    /// <inheritdoc/>
    public async Task<Altinn3LibraryCodeListResponse> GetAltinn3LibraryCodeList(
        string org,
        string codeListId,
        string version,
        CancellationToken cancellationToken
    )
    {
        // The caller handles the exception and logs it.
        using var response = await _httpClient.GetAsync(
            $"{Uri.EscapeDataString(org)}/code_lists/{Uri.EscapeDataString(codeListId)}/{Uri.EscapeDataString(version)}.json",
            cancellationToken
        );

        if (response.StatusCode != HttpStatusCode.OK)
        {
            throw new HttpRequestException(
                $"Unexpected response from Altinn3Library. Status code: {response.StatusCode}"
            );
        }

        return await JsonSerializerPermissive.Deserialize<Altinn3LibraryCodeListResponse>(
            response.Content,
            cancellationToken
        );
    }
}
