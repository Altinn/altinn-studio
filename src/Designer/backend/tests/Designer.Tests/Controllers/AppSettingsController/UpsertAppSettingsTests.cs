using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Threading.Tasks;
using Altinn.Studio.Designer.Services.Interfaces;
using Altinn.Studio.Designer.Services.Interfaces.Organisation;
using Designer.Tests.Controllers.ApiTests;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using Xunit;

namespace Designer.Tests.Controllers.AppSettingsController;

public class UpsertAppSettingsTests(WebApplicationFactory<Program> factory)
    : DesignerEndpointsTestsBase<UpsertAppSettingsTests>(factory),
        IClassFixture<WebApplicationFactory<Program>>
{
    private const string Url = "designer/api/v1/ttd/apps-test/app-settings";

    private readonly Mock<IAppSettingsService> _appSettingsServiceMock = new();
    private readonly Mock<IUserOrganizationService> _userOrganizationServiceMock = new();

    protected override void ConfigureTestServices(IServiceCollection services)
    {
        base.ConfigureTestServices(services);
        _userOrganizationServiceMock.Setup(s => s.UserIsMemberOfOrganization(It.IsAny<string>())).ReturnsAsync(true);
        services.AddSingleton(_appSettingsServiceMock.Object);
        services.AddSingleton(_userOrganizationServiceMock.Object);
    }

    [Fact]
    public async Task Upsert_WithAnInvalidAntiforgeryToken_IsRefused()
    {
        using HttpRequestMessage request = new(HttpMethod.Put, Url);
        request.Headers.Add("X-XSRF-TOKEN", "invalid");
        request.Content = JsonContent.Create(new { undeployOnInactivity = true });

        using HttpResponseMessage response = await HttpClient.SendAsync(request);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        _appSettingsServiceMock.VerifyNoOtherCalls();
    }
}
