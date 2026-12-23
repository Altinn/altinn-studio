using System.Collections.Generic;
using System.Threading.Tasks;
using Altinn.Studio.Designer.Clients.Interfaces;
using Altinn.Studio.Designer.Configuration;
using Altinn.Studio.Designer.RepositoryClient.Model;
using Altinn.Studio.Designer.Services.Implementation;
using Moq;
using Xunit;

namespace Designer.Tests.Services;

public class StudioPlatformAccessServiceTests
{
    private readonly Mock<IGiteaClient> _giteaClient = new();
    private readonly StudioPlatformAccessSettings _settings = new() { Org = "als", Team = "Platform-Insights" };

    [Theory]
    [InlineData("als", "Platform-Insights", true)]
    [InlineData("ALS", "platform-insights", true)]
    [InlineData("als", "Admin-TT02", false)]
    [InlineData("ttd", "Platform-Insights", false)]
    public async Task HasPlatformAccess_ShouldRequireTheConfiguredTeamInTheConfiguredOrg(
        string org,
        string team,
        bool expected
    )
    {
        _giteaClient
            .Setup(c => c.GetTeams())
            .ReturnsAsync([
                new Team
                {
                    Name = team,
                    Organization = new Organization { Username = org },
                },
            ]);

        Assert.Equal(expected, await CreateService().HasPlatformAccess());
    }

    [Fact]
    public async Task HasPlatformAccess_WhenTheUserHasNoTeams_ShouldDeny()
    {
        _giteaClient.Setup(c => c.GetTeams()).ReturnsAsync([]);

        Assert.False(await CreateService().HasPlatformAccess());
    }

    [Fact]
    public async Task HasPlatformAccess_WhenOneOfSeveralTeamsMatches_ShouldGrant()
    {
        _giteaClient
            .Setup(c => c.GetTeams())
            .ReturnsAsync([
                new Team
                {
                    Name = "Owners",
                    Organization = new Organization { Username = "ttd" },
                },
                new Team
                {
                    Name = "Platform-Insights",
                    Organization = new Organization { Username = "als" },
                },
            ]);

        Assert.True(await CreateService().HasPlatformAccess());
    }

    private StudioPlatformAccessService CreateService() => new(_giteaClient.Object, _settings);
}
