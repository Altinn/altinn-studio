using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Altinn.Platform.Storage.Interface.Enums;
using Altinn.Studio.Designer.Exceptions.SourceControl;
using Altinn.Studio.Designer.Filters.Git;
using Altinn.Studio.Designer.Models;
using Altinn.Studio.Designer.Models.Dto;
using Altinn.Studio.Designer.Services.Interfaces;
using Designer.Tests.Controllers.ApiTests;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using Xunit;

namespace Designer.Tests.Controllers.AppStatusController;

public class AppStatusControllerTests(WebApplicationFactory<Program> factory)
    : DesignerEndpointsTestsBase<AppStatusControllerTests>(factory),
        IClassFixture<WebApplicationFactory<Program>>
{
    private const string Url = "designer/api/ttd/apps-test/app-status";

    private readonly Mock<IAppStatusService> _appStatusServiceMock = new();

    protected override void ConfigureTestServices(IServiceCollection services)
    {
        base.ConfigureTestServices(services);
        services.AddSingleton(_appStatusServiceMock.Object);
    }

    [Fact]
    public async Task GetAppStatus_ReturnsTheCommittedStatusByName()
    {
        _appStatusServiceMock
            .Setup(s => s.GetCommittedAppStatus(It.Is<AltinnRepoEditingContext>(c => c.Repo == "apps-test")))
            .ReturnsAsync(AppStatus.Completed);

        using HttpResponseMessage response = await HttpClient.GetAsync(Url);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("""{"status":"Completed"}""", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task GetAppStatus_WithoutAStatus_ReturnsAnEmptyObject()
    {
        _appStatusServiceMock
            .Setup(s => s.GetCommittedAppStatus(It.IsAny<AltinnRepoEditingContext>()))
            .ReturnsAsync((AppStatus?)null);

        using HttpResponseMessage response = await HttpClient.GetAsync(Url);

        Assert.Equal("{}", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task SetAppStatus_PassesTheStatusAndWhatToDoWithOtherChanges()
    {
        using HttpResponseMessage response = await HttpClient.PutAsJsonAsync(
            Url,
            new { status = "Completed", otherChanges = "Discard" }
        );

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        _appStatusServiceMock.Verify(s =>
            s.SetAppStatus(
                It.Is<AltinnAuthenticatedRepoEditingContext>(c => c.Repo == "apps-test" && c.Developer == "testUser"),
                AppStatus.Completed,
                OtherAppMetadataChanges.Discard,
                It.IsAny<CancellationToken>()
            )
        );
    }

    [Fact]
    public async Task SetAppStatus_WithOtherUncommittedChanges_RespondsConflictWithItsErrorCode()
    {
        _appStatusServiceMock
            .Setup(s =>
                s.SetAppStatus(
                    It.IsAny<AltinnAuthenticatedRepoEditingContext>(),
                    It.IsAny<AppStatus>(),
                    null,
                    It.IsAny<CancellationToken>()
                )
            )
            .ThrowsAsync(new OtherAppMetadataChangesException());

        using HttpResponseMessage response = await HttpClient.PutAsJsonAsync(Url, new { status = "Completed" });

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        using JsonDocument problem = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal(GitErrorCodes.OtherAppMetadataChanges, problem.RootElement.GetProperty("errorCode").GetString());
    }

    [Theory]
    [InlineData("Withdrawn")]
    [InlineData("Deprecated")]
    public async Task SetAppStatus_WithAStatusABuildCannotCarry_IsRefused(string status)
    {
        using HttpResponseMessage response = await HttpClient.PutAsJsonAsync(Url, new { status });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        _appStatusServiceMock.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task SetAppStatus_WithAnInvalidAntiforgeryToken_IsRefused()
    {
        using HttpRequestMessage request = new(HttpMethod.Put, Url);
        request.Headers.Add("X-XSRF-TOKEN", "invalid");
        request.Content = JsonContent.Create(new { status = "Completed" });

        using HttpResponseMessage response = await HttpClient.SendAsync(request);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        _appStatusServiceMock.VerifyNoOtherCalls();
    }
}
