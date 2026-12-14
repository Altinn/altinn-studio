using System.Net;
using Altinn.Platform.Authentication.Configuration;
using LocalTest.Clients.CdnAltinnOrgs;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace LocalTest.Tests.TestData;

/// <summary>An <see cref="AltinnOrgsClient"/> that answers from memory instead of the CDN.</summary>
internal static class FakeAltinnOrgs
{
    public const string Json = """
        {
          "orgs": {
            "digdir": { "name": { "nb": "Digitaliseringsdirektoratet" }, "orgnr": "991825827" },
            "skd": { "name": { "nb": "Skatteetaten", "en": "Norwegian Tax Administration" }, "orgnr": "974761076" },
            "ttd": { "name": { "nb": "Testdepartementet" }, "orgnr": "" }
          }
        }
        """;

    /// <summary>A client that gets <paramref name="json"/>, or fails as when offline if it is null.</summary>
    public static AltinnOrgsClient Client(string? json = Json) => Client(json, out _);

    /// <inheritdoc cref="Client(string?)"/>
    /// <param name="requests">Counts the requests the client sends to the CDN.</param>
    public static AltinnOrgsClient Client(string? json, out RequestCounter requests) =>
        new(
            new HttpClient(new Handler(json, requests = new RequestCounter())),
            Options.Create(new GeneralSettings { OrganisationRepositoryLocation = "https://cdn.test/orgs/altinn-orgs.json" }),
            new MemoryCache(new MemoryCacheOptions()),
            NullLogger<AltinnOrgsClient>.Instance
        );

    public sealed class RequestCounter
    {
        public int Count { get; set; }
    }

    private sealed class Handler(string? json, RequestCounter requests) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken
        )
        {
            requests.Count++;
            return json is null
                ? throw new HttpRequestException("No network")
                : Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json) });
        }
    }
}
