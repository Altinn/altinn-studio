using System.Net;
using System.Net.Http;
using System.Threading.Tasks;
using Designer.Tests.Controllers.ApiTests;
using Microsoft.AspNetCore.Mvc.Testing;
using Xunit;

namespace Designer.Tests.Hosting;

// The load balancer terminates TLS. It sets the HSTS policy and redirects HTTP to HTTPS, so Designer does neither.
public class TlsTerminationTests
    : DesignerEndpointsTestsBase<TlsTerminationTests>,
        IClassFixture<WebApplicationFactory<Program>>
{
    private const string Url = "designer/api/user/current";

    public TlsTerminationTests(WebApplicationFactory<Program> factory)
        : base(factory) { }

    // A second Strict-Transport-Security header next to the load balancer's makes the policy invalid.
    // HSTS skips localhost, so the request names Studio's host.
    [Fact]
    public async Task HttpsResponse_HasNoStrictTransportSecurityHeader()
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, $"https://altinn.studio/{Url}");

        using HttpResponseMessage response = await HttpClient.SendAsync(request);

        Assert.False(response.Headers.Contains("Strict-Transport-Security"));
    }

    // The health probes and in-cluster callers reach Designer over plain HTTP. With an HTTPS port configured, as
    // ASPNETCORE_HTTPS_PORT would set it, a redirect to HTTPS would turn them away.
    [Fact]
    public async Task PlainHttpRequest_WithHttpsPortConfigured_IsNotRedirected()
    {
        JsonConfigOverrides.Add("""{ "https_port": 443 }""");
        using var request = new HttpRequestMessage(HttpMethod.Get, $"http://altinn.studio/{Url}");

        using HttpResponseMessage response = await HttpClient.SendAsync(request);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }
}
