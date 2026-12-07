using System.Net.Http;
using System.Text.Json;
using System.Threading.Tasks;
using Altinn.Platform.Authentication.Configuration;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;

namespace LocalTest.Clients.CdnAltinnOrgs;

/// <summary>
/// Access data from https://altinncdn.no/orgs/altinn-orgs.json
/// </summary>
public class AltinnOrgsClient
{
    private const string CacheKey = "CDN_ALTINN_ORGS";
    private const string FailureCacheKey = "CDN_ALTINN_ORGS_FAILED";
    private static readonly TimeSpan _cacheDuration = TimeSpan.FromHours(1);
    private static readonly TimeSpan _failureCacheDuration = TimeSpan.FromMinutes(1);

    // Test data and tokens wait for the list, and an app gives up on a token after 30 seconds
    private static readonly TimeSpan _downloadTimeout = TimeSpan.FromSeconds(10);
    private static JsonSerializerOptions JSON_OPTIONS = new JsonSerializerOptions(JsonSerializerDefaults.Web);
    private readonly HttpClient _client;
    private readonly GeneralSettings _authOptions;
    private readonly IMemoryCache _cache;
    private readonly ILogger<AltinnOrgsClient> _logger;

    public AltinnOrgsClient(HttpClient client, IOptions<GeneralSettings> authOptions, IMemoryCache cache, ILogger<AltinnOrgsClient> logger)
    {
        _logger = logger;
        _client = client;
        _authOptions = authOptions.Value;
        _cache = cache;
    }

    /// <summary>
    /// The service owners from the CDN. The list changes rarely and test data is built from it often, so it is kept
    /// for an hour. A failed or slow download is remembered for a minute, in which calls fail at once instead of
    /// waiting for the CDN again.
    /// </summary>
    public async Task<CdnOrgs> GetCdnOrgs()
    {
        if (_cache.TryGetValue(CacheKey, out CdnOrgs? cached) && cached is not null)
        {
            return cached;
        }

        if (_cache.TryGetValue(FailureCacheKey, out Exception? failure) && failure is not null)
        {
            throw new HttpRequestException("The CDN's list of service owners could not be downloaded recently.", failure);
        }

        try
        {
            using var timeout = new CancellationTokenSource(_downloadTimeout);
            var orgsJson = await _client.GetByteArrayAsync(_authOptions.GetOrganisationRepositoryLocation, timeout.Token);
            var orgs = JsonSerializer.Deserialize<CdnOrgs>(orgsJson, JSON_OPTIONS) ?? throw new JsonException("altinn-orgs response was \"null\"");
            _cache.Set(CacheKey, orgs, _cacheDuration);
            return orgs;
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or JsonException)
        {
            _cache.Set(FailureCacheKey, e, _failureCacheDuration);
            throw;
        }
    }

    /// <summary>
    /// Digdir's organization number, which <c>ttd</c>, the test service owner, uses as Altinn Authentication and the app
    /// backend give it. <c>ttd</c> has none of its own in the CDN's list.
    /// </summary>
    public const string TestOrgNumber = "991825827";

    /// <summary>
    /// The organization number for a service owner's token. <c>ttd</c> always gets <see cref="TestOrgNumber"/>,
    /// without the CDN. Any other org gets its number from the CDN's list, or <see cref="TestOrgNumber"/> when the list
    /// has none for it or cannot be downloaded, so that a local run always gets a token an app accepts.
    /// </summary>
    public async Task<string> GetOrgNumberForToken(string org)
    {
        if (string.Equals(org, "ttd", StringComparison.OrdinalIgnoreCase))
        {
            return TestOrgNumber;
        }

        try
        {
            var orgs = await GetCdnOrgs();
            // The CDN's codes are lowercase, as the token's org claim is
            if (orgs.Orgs?.TryGetValue(org.ToLowerInvariant(), out var value) == true && !string.IsNullOrEmpty(value?.Orgnr))
            {
                return value.Orgnr;
            }

            _logger.LogWarning(
                "The service owner {Org} has no organization number in the CDN's list, so its token gets {OrgNumber}.",
                org,
                TestOrgNumber
            );
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or JsonException)
        {
            _logger.LogWarning(
                e,
                "Could not get the service owners from the CDN, so the token for {Org} gets {OrgNumber}.",
                org,
                TestOrgNumber
            );
        }

        return TestOrgNumber;
    }
}
