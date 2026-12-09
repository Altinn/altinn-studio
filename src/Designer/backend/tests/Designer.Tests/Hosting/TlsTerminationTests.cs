using System.Net;
using System.Net.Http;
using System.Threading.Tasks;
using Designer.Tests.Controllers.ApiTests;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace Designer.Tests.Hosting;

// The load balancer terminates TLS. It sets the HSTS policy and redirects HTTP to HTTPS, so Designer does neither.
public class TlsTerminationTests
    : DesignerEndpointsTestsBase<TlsTerminationTests>,
        IClassFixture<WebApplicationFactory<Program>>
{
    public TlsTerminationTests(WebApplicationFactory<Program> factory)
        : base(factory) { }

    // With a second Strict-Transport-Security header, browsers apply only the first one, which may be Designer's
    // rather than the load balancer's. HSTS skips localhost, so the request names Studio's host.
    [Fact]
    public async Task HttpsResponse_HasNoStrictTransportSecurityHeader()
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "https://altinn.studio/designer/api/user/current");

        using HttpResponseMessage response = await HttpClient.SendAsync(request);

        Assert.False(response.Headers.Contains("Strict-Transport-Security"));
    }

    // The health probes reach Designer over plain HTTP. With an HTTPS port configured, as ASPNETCORE_HTTPS_PORT would
    // set it, a redirect to HTTPS would fail them.
    [Fact]
    public async Task PlainHttpHealthProbe_WithHttpsPortConfigured_IsNotRedirected()
    {
        JsonConfigOverrides.Add("""{ "https_port": 443 }""");
        using HttpClient client = CreateClientWithoutHandlers();

        using HttpResponseMessage response = await client.GetAsync("http://altinn.studio/health");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    // The default client first fetches an XSRF token over http://localhost, which would hide which request was
    // redirected.
    private HttpClient CreateClientWithoutHandlers()
    {
        IConfiguration configuration = new ConfigurationBuilder()
            .AddJsonFile(GetConfigPath(), false, false)
            .AddJsonStream(GenerateJsonOverrideConfig())
            .Build();

        return CreateTestClient(builder =>
        {
            builder.UseConfiguration(configuration);
            builder.ConfigureTestServices(ConfigureTestServices);
        });
    }
}
