using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Altinn.Studio.Designer.Clients.Interfaces;
using Altinn.Studio.Designer.Configuration;
using Altinn.Studio.Designer.Enums;
using Altinn.Studio.Designer.Models;
using Altinn.Studio.Designer.Services.Interfaces.Checkouts;
using Designer.Tests.Controllers.ApiTests;
using Designer.Tests.Mocks;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using Xunit;

namespace Designer.Tests.Controllers.RepositoryController;

public class DiscardChangesTests
    : DesignerEndpointsTestsBase<DiscardChangesTests>,
        IClassFixture<WebApplicationFactory<Program>>
{
    private readonly Mock<IRepoCheckout> _checkoutMock = new Mock<IRepoCheckout>();
    private static string VersionPrefix => "/designer/api/repos";

    public DiscardChangesTests(WebApplicationFactory<Program> factory)
        : base(factory) { }

    protected override void ConfigureTestServices(IServiceCollection services)
    {
        base.ConfigureTestServices(services);
        services.Configure<ServiceRepositorySettings>(c => c.RepositoryLocation = TestRepositoriesLocation);
        services.AddSingleton<IGiteaClient, IGiteaClientMock>();
        services.AddSingleton(_checkoutMock.Object);
    }

    [Theory]
    [InlineData("ttd", "apps-test")]
    [InlineData("ttd", "repo-with-changes")]
    public async Task DiscardLocalChanges_WithUncommittedChanges_ReturnsCleanRepoStatus(string org, string repo)
    {
        // Arrange
        string uri = $"{VersionPrefix}/repo/{org}/{repo}/discard-changes";
        var expectedRepoStatus = new RepoStatus
        {
            RepositoryStatus = RepositoryStatus.Ok,
            CurrentBranch = "main",
            ContentStatus = new List<RepositoryContent>(),
        };
        AltinnRepoEditingContext editingContext = AltinnRepoEditingContext.FromOrgRepoDeveloper(org, repo, "testUser");

        _checkoutMock
            .Setup(x => x.DiscardChanges(editingContext, It.IsAny<CancellationToken>()))
            .ReturnsAsync(expectedRepoStatus);

        // Act
        using HttpResponseMessage response = await HttpClient.PostAsync(uri, null);
        var responseContent = await response.Content.ReadAsAsync<RepoStatus>();

        // Assert
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.NotNull(responseContent);
        Assert.Equal(RepositoryStatus.Ok, responseContent.RepositoryStatus);
        Assert.Empty(responseContent.ContentStatus);
        _checkoutMock.Verify(x => x.DiscardChanges(editingContext, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Theory]
    [InlineData("ttd", "apps-test")]
    public async Task DiscardLocalChanges_NoChanges_ReturnsRepoStatus(string org, string repo)
    {
        // Arrange
        string uri = $"{VersionPrefix}/repo/{org}/{repo}/discard-changes";
        var expectedRepoStatus = new RepoStatus
        {
            RepositoryStatus = RepositoryStatus.Ok,
            CurrentBranch = "main",
            ContentStatus = new List<RepositoryContent>(),
        };
        AltinnRepoEditingContext editingContext = AltinnRepoEditingContext.FromOrgRepoDeveloper(org, repo, "testUser");

        _checkoutMock
            .Setup(x => x.DiscardChanges(editingContext, It.IsAny<CancellationToken>()))
            .ReturnsAsync(expectedRepoStatus);

        // Act
        using HttpResponseMessage response = await HttpClient.PostAsync(uri, null);
        var responseContent = await response.Content.ReadAsAsync<RepoStatus>();

        // Assert
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.NotNull(responseContent);
        Assert.Equal(RepositoryStatus.Ok, responseContent.RepositoryStatus);
        _checkoutMock.Verify(x => x.DiscardChanges(editingContext, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task DiscardLocalChanges_RepositoryNotFound_ReturnsNotFound()
    {
        // Arrange
        string org = "ttd";
        string repo = "non-existing-repo";
        string uri = $"{VersionPrefix}/repo/{org}/{repo}/discard-changes";
        AltinnRepoEditingContext editingContext = AltinnRepoEditingContext.FromOrgRepoDeveloper(org, repo, "testUser");

        _checkoutMock
            .Setup(x => x.DiscardChanges(editingContext, It.IsAny<CancellationToken>()))
            .ThrowsAsync(new LibGit2Sharp.RepositoryNotFoundException("Repository not found"));

        // Act
        using HttpResponseMessage response = await HttpClient.PostAsync(uri, null);

        // Assert
        // RepositoryNotFoundException is handled by global exception handler and returns NotFound
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        _checkoutMock.Verify(x => x.DiscardChanges(editingContext, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Theory]
    [InlineData("ttd", "apps-test", "main")]
    [InlineData("ttd", "apps-test", "feature/test")]
    public async Task DiscardLocalChanges_MultipleFiles_DiscardsAll(string org, string repo, string branchName)
    {
        // Arrange
        string uri = $"{VersionPrefix}/repo/{org}/{repo}/discard-changes";

        // Repo status after discarding should be clean
        var expectedRepoStatus = new RepoStatus
        {
            RepositoryStatus = RepositoryStatus.Ok,
            CurrentBranch = branchName,
            ContentStatus = new List<RepositoryContent>(),
        };
        AltinnRepoEditingContext editingContext = AltinnRepoEditingContext.FromOrgRepoDeveloper(org, repo, "testUser");

        _checkoutMock
            .Setup(x => x.DiscardChanges(editingContext, It.IsAny<CancellationToken>()))
            .ReturnsAsync(expectedRepoStatus);

        // Act
        using HttpResponseMessage response = await HttpClient.PostAsync(uri, null);
        var responseContent = await response.Content.ReadAsAsync<RepoStatus>();

        // Assert
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.NotNull(responseContent);
        Assert.Equal(branchName, responseContent.CurrentBranch);
        Assert.Empty(responseContent.ContentStatus);
        _checkoutMock.Verify(x => x.DiscardChanges(editingContext, It.IsAny<CancellationToken>()), Times.Once);
    }
}
