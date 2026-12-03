using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Altinn.Studio.Designer.Clients.Interfaces;
using Altinn.Studio.Designer.Models.Platform;
using Altinn.Studio.Designer.RepositoryClient.Model;
using Altinn.Studio.Designer.Services.Interfaces;
using Designer.Tests.Controllers.ApiTests;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using Xunit;

namespace Designer.Tests.Controllers.Platform;

public class PlatformPublishedAppsControllerTests
    : DesignerEndpointsTestsBase<PlatformPublishedAppsControllerTests>,
        IClassFixture<WebApplicationFactory<Program>>
{
    private const string Url = "/designer/api/v1/platform/published-apps";
    private const string UserPermissionsUrl = "/designer/api/user/platform-permissions";

    private readonly Mock<IPlatformPublishedAppsService> _serviceMock = new();
    private readonly Mock<IGiteaClient> _giteaClientMock = new();

    public PlatformPublishedAppsControllerTests(WebApplicationFactory<Program> factory)
        : base(factory) { }

    protected override void ConfigureTestServices(IServiceCollection services)
    {
        base.ConfigureTestServices(services);
        GrantTeam("als", "Platform-Insights");
        services.AddSingleton(_serviceMock.Object);
        services.AddSingleton(_giteaClientMock.Object);
    }

    [Fact]
    public async Task GetPublishedApps_WhenUserIsInThePlatformTeam_ReturnsTheCountsOfTheEnvironment()
    {
        _serviceMock
            .Setup(s => s.GetPublishedAppsAsync("production", 6, It.IsAny<CancellationToken>()))
            .ReturnsAsync(
                new PlatformPublishedApps
                {
                    Environment = "production",
                    CountedAt = new DateTimeOffset(2026, 12, 3, 4, 0, 0, TimeSpan.Zero),
                    PeriodStart = new DateOnly(2026, 12, 2),
                    AppCount = 142,
                    ServiceOwners =
                    [
                        new()
                        {
                            Org = "ssb",
                            AppCount = 142,
                            CountedOn = new DateOnly(2026, 12, 3),
                            AppCountAtPeriodStart = 140,
                        },
                    ],
                    History =
                    [
                        new()
                        {
                            Date = new DateOnly(2026, 12, 3),
                            AppCount = 142,
                            AddedCount = 3,
                            RemovedCount = 1,
                        },
                    ],
                }
            );

        using var response = await HttpClient.GetAsync($"{Url}?environment=production");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var json = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(142, json.GetProperty("appCount").GetInt32());
        Assert.Equal("2026-12-02", json.GetProperty("periodStart").GetString());
        var owner = Assert.Single(json.GetProperty("serviceOwners").EnumerateArray());
        Assert.Equal("ssb", owner.GetProperty("org").GetString());
        Assert.Equal(140, owner.GetProperty("appCountAtPeriodStart").GetInt32());
        var day = Assert.Single(json.GetProperty("history").EnumerateArray());
        Assert.Equal("2026-12-03", day.GetProperty("date").GetString());
        Assert.Equal(3, day.GetProperty("addedCount").GetInt32());
    }

    [Fact]
    public async Task GetPublishedApps_WithMonths_ShouldPassThePeriodAndTheEnvironmentInLowerCase()
    {
        _serviceMock
            .Setup(s => s.GetPublishedAppsAsync("tt02", 12, It.IsAny<CancellationToken>()))
            .ReturnsAsync(
                new PlatformPublishedApps
                {
                    Environment = "tt02",
                    AppCount = 0,
                    ServiceOwners = [],
                    History = [],
                }
            );

        using var response = await HttpClient.GetAsync($"{Url}?environment=TT02&months=12");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        _serviceMock.Verify(s => s.GetPublishedAppsAsync("tt02", 12, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Theory]
    [InlineData("")]
    [InlineData("?environment=")]
    [InlineData("?environment=at22")]
    [InlineData("?environment=tt02&months=0")]
    [InlineData("?environment=tt02&months=25")]
    public async Task GetPublishedApps_WithInvalidQuery_ReturnsBadRequest(string query)
    {
        using var response = await HttpClient.GetAsync($"{Url}{query}");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        _serviceMock.VerifyNoOtherCalls();
    }

    [Theory]
    [InlineData("als", "Admin-TT02")]
    [InlineData("ttd", "Platform-Insights")]
    public async Task GetPublishedApps_WhenUserIsNotInThePlatformTeam_ReturnsForbidden(string org, string team)
    {
        _ = HttpClient;
        GrantTeam(org, team);

        using var response = await HttpClient.GetAsync($"{Url}?environment=production");

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        _serviceMock.VerifyNoOtherCalls();
    }

    [Theory]
    [InlineData("als", "Platform-Insights", true)]
    [InlineData("ttd", "Platform-Insights", false)]
    public async Task GetUserPlatformPermissions_ShouldTellWhetherTheUserIsInThePlatformTeam(
        string org,
        string team,
        bool expected
    )
    {
        _ = HttpClient;
        GrantTeam(org, team);

        using var response = await HttpClient.GetAsync(UserPermissionsUrl);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var json = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(expected, json.GetProperty("hasPlatformAccess").GetBoolean());
    }

    private void GrantTeam(string org, string team)
    {
        _giteaClientMock
            .Setup(c => c.GetTeams())
            .ReturnsAsync(
                new List<Team>
                {
                    new()
                    {
                        Name = team,
                        Organization = new Organization { Username = org },
                    },
                }
            );
    }
}
