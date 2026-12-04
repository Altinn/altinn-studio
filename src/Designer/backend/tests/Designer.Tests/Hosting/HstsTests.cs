using System.Net.Http;
using System.Threading.Tasks;
using Designer.Tests.Controllers.ApiTests;
using Microsoft.AspNetCore.Mvc.Testing;
using Xunit;

namespace Designer.Tests.Hosting;

public class HstsTests : DesignerEndpointsTestsBase<HstsTests>, IClassFixture<WebApplicationFactory<Program>>
{
    public HstsTests(WebApplicationFactory<Program> factory)
        : base(factory) { }

    // The load balancer sets the HSTS policy. A second Strict-Transport-Security header from Designer makes the
    // policy invalid, so Designer must not send one. HSTS skips localhost, so the request names Studio's host.
    [Fact]
    public async Task HttpsResponse_HasNoStrictTransportSecurityHeader()
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "https://altinn.studio/designer/api/user/current");

        using HttpResponseMessage response = await HttpClient.SendAsync(request);

        Assert.False(response.Headers.Contains("Strict-Transport-Security"));
    }
}
