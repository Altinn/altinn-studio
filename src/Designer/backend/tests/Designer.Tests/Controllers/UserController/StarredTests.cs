using System.Net;
using System.Net.Http;
using System.Threading.Tasks;
using Altinn.Studio.Designer.Clients.Interfaces;
using Designer.Tests.Controllers.ApiTests;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using Xunit;

namespace Designer.Tests.Controllers.UserController;

public class StarredTests(WebApplicationFactory<Program> factory)
    : DesignerEndpointsTestsBase<StarredTests>(factory),
        IClassFixture<WebApplicationFactory<Program>>
{
    private const string Url = "designer/api/user/starred/ttd/apps-test";

    private readonly Mock<IGiteaClient> _giteaClientMock = new();

    protected override void ConfigureTestServices(IServiceCollection services)
    {
        base.ConfigureTestServices(services);
        services.AddSingleton(_giteaClientMock.Object);
    }

    [Theory]
    [InlineData("PUT")]
    [InlineData("DELETE")]
    public async Task Starred_WithAnInvalidAntiforgeryToken_IsRefused(string method)
    {
        using HttpRequestMessage request = new(new HttpMethod(method), Url);
        request.Headers.Add("X-XSRF-TOKEN", "invalid");

        using HttpResponseMessage response = await HttpClient.SendAsync(request);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        _giteaClientMock.Verify(c => c.PutStarred(It.IsAny<string>(), It.IsAny<string>()), Times.Never);
        _giteaClientMock.Verify(c => c.DeleteStarred(It.IsAny<string>(), It.IsAny<string>()), Times.Never);
    }
}
