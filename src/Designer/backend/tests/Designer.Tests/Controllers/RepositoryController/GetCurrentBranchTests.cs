using System.Net;
using System.Net.Http;
using System.Threading.Tasks;
using Altinn.Studio.Designer.Clients.Interfaces;
using Altinn.Studio.Designer.Configuration;
using Altinn.Studio.Designer.Models;
using Altinn.Studio.Designer.Services.Interfaces.Checkouts;
using Designer.Tests.Controllers.ApiTests;
using Designer.Tests.Mocks;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using Xunit;

namespace Designer.Tests.Controllers.RepositoryController;

public class GetCurrentBranchTests
    : DesignerEndpointsTestsBase<GetCurrentBranchTests>,
        IClassFixture<WebApplicationFactory<Program>>
{
    private readonly Mock<IRepoCheckout> _checkoutMock = new Mock<IRepoCheckout>();
    private static string VersionPrefix => "/designer/api/repos";

    public GetCurrentBranchTests(WebApplicationFactory<Program> factory)
        : base(factory) { }

    protected override void ConfigureTestServices(IServiceCollection services)
    {
        services.Configure<ServiceRepositorySettings>(c => c.RepositoryLocation = TestRepositoriesLocation);
        services.AddSingleton<IGiteaClient, IGiteaClientMock>();
        services.AddSingleton(_checkoutMock.Object);
    }

    [Theory]
    [InlineData("ttd", "apps-test", "master")]
    [InlineData("ttd", "apps-test", "main")]
    [InlineData("ttd", "apps-test", "feature/new-feature")]
    public async Task GetCurrentBranch_ValidRepository_ReturnsCurrentBranchInfo(
        string org,
        string repo,
        string branchName
    )
    {
        // Arrange
        string uri = $"{VersionPrefix}/repo/{org}/{repo}/current-branch";
        var expectedBranchInfo = new CurrentBranchInfo { BranchName = branchName };
        AltinnRepoEditingContext editingContext = AltinnRepoEditingContext.FromOrgRepoDeveloper(org, repo, "testUser");

        _checkoutMock.Setup(x => x.CurrentBranch(editingContext)).Returns(expectedBranchInfo);

        // Act
        using HttpResponseMessage response = await HttpClient.GetAsync(uri);
        var responseContent = await response.Content.ReadAsAsync<CurrentBranchInfo>();

        // Assert
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.NotNull(responseContent);
        Assert.Equal(branchName, responseContent.BranchName);
        _checkoutMock.Verify(x => x.CurrentBranch(editingContext), Times.Once);
    }

    [Fact]
    public async Task GetCurrentBranch_RepositoryNotFound_ReturnsNotFound()
    {
        // Arrange
        string org = "ttd";
        string repo = "non-existing-repo";
        string uri = $"{VersionPrefix}/repo/{org}/{repo}/current-branch";
        AltinnRepoEditingContext editingContext = AltinnRepoEditingContext.FromOrgRepoDeveloper(org, repo, "testUser");

        _checkoutMock
            .Setup(x => x.CurrentBranch(editingContext))
            .Throws(new LibGit2Sharp.RepositoryNotFoundException("Repository not found"));

        // Act
        using HttpResponseMessage response = await HttpClient.GetAsync(uri);

        // Assert
        // RepositoryNotFoundException is handled by global exception handler and returns NotFound
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        _checkoutMock.Verify(x => x.CurrentBranch(editingContext), Times.Once);
    }
}
