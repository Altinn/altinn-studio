using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Altinn.Studio.Designer.Enums;
using Altinn.Studio.Designer.Models;
using Altinn.Studio.Designer.Models.Checkouts;
using Altinn.Studio.Designer.Services.Interfaces.Checkouts;
using Designer.Tests.Controllers.ApiTests;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using Xunit;

namespace Designer.Tests.Controllers.RepositoryController;

public class CheckoutBranchTests
    : DesignerEndpointsTestsBase<CheckoutBranchTests>,
        IClassFixture<WebApplicationFactory<Program>>
{
    private readonly Mock<IRepoCheckout> _checkoutMock = new Mock<IRepoCheckout>();
    private static string VersionPrefix => "/designer/api/repos";
    private const string TestUser = "testUser";
    private const string TestAuthHandlerTokenValue = "test-access-token-for-git-operations";

    public CheckoutBranchTests(WebApplicationFactory<Program> factory)
        : base(factory) { }

    protected override void ConfigureTestServices(IServiceCollection services)
    {
        base.ConfigureTestServices(services);
        services.AddSingleton(_checkoutMock.Object);
    }

    [Theory]
    [InlineData("ttd", "apps-test", "feature/new-branch")]
    [InlineData("ttd", "apps-test", "main")]
    [InlineData("ttd", "apps-test", "develop")]
    public async Task CheckoutBranch_ValidBranch_ReturnsRepoStatus(string org, string repo, string branchName)
    {
        // Arrange
        string uri = $"{VersionPrefix}/repo/{org}/{repo}/checkout";
        var expectedRepoStatus = new RepoStatus { RepositoryStatus = RepositoryStatus.Ok, CurrentBranch = branchName };
        AltinnAuthenticatedRepoEditingContext authenticatedContext =
            AltinnAuthenticatedRepoEditingContext.FromOrgRepoDeveloperToken(
                org,
                repo,
                TestUser,
                TestAuthHandlerTokenValue
            );

        _checkoutMock
            .Setup(x => x.SwitchBranch(authenticatedContext, branchName, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new SwitchResult.Switched(expectedRepoStatus));

        var request = new CheckoutBranchRequest { BranchName = branchName };
        using var content = new StringContent(
            JsonSerializer.Serialize(request, JsonSerializerOptions),
            Encoding.UTF8,
            "application/json"
        );

        // Act
        using HttpResponseMessage response = await HttpClient.PostAsync(uri, content);
        var responseContent = await response.Content.ReadAsAsync<RepoStatus>();

        // Assert
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.NotNull(responseContent);
        Assert.Equal(branchName, responseContent.CurrentBranch);
        Assert.Equal(RepositoryStatus.Ok, responseContent.RepositoryStatus);
        _checkoutMock.Verify(
            x => x.SwitchBranch(authenticatedContext, branchName, It.IsAny<CancellationToken>()),
            Times.Once
        );
    }

    [Theory]
    [InlineData("ttd", "apps-test", "feature/branch-with-changes")]
    public async Task CheckoutBranch_WithUncommittedChanges_ReturnsConflict(
        string org,
        string repo,
        string targetBranch
    )
    {
        // Arrange
        string uri = $"{VersionPrefix}/repo/{org}/{repo}/checkout";
        string currentBranch = "main";
        AltinnAuthenticatedRepoEditingContext authenticatedContext =
            AltinnAuthenticatedRepoEditingContext.FromOrgRepoDeveloperToken(
                org,
                repo,
                TestUser,
                TestAuthHandlerTokenValue
            );

        SwitchResult blocked = new SwitchResult.UncommittedChanges(
            currentBranch,
            [
                new RepositoryContent { FilePath = "src/file1.cs", FileStatus = FileStatus.ModifiedInWorkdir },
                new RepositoryContent { FilePath = "src/file2.cs", FileStatus = FileStatus.NewInWorkdir },
            ]
        );

        _checkoutMock
            .Setup(x => x.SwitchBranch(authenticatedContext, targetBranch, It.IsAny<CancellationToken>()))
            .ReturnsAsync(blocked);

        var request = new CheckoutBranchRequest { BranchName = targetBranch };
        using var content = new StringContent(
            JsonSerializer.Serialize(request, JsonSerializerOptions),
            Encoding.UTF8,
            "application/json"
        );

        // Act
        using HttpResponseMessage response = await HttpClient.PostAsync(uri, content);

        // Assert
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);

        var responseContent = await response.Content.ReadAsAsync<UncommittedChangesError>();
        Assert.NotNull(responseContent);
        Assert.Equal(currentBranch, responseContent.CurrentBranch);
        Assert.Equal(targetBranch, responseContent.TargetBranch);
        Assert.Equal(2, responseContent.UncommittedFiles.Count);
        _checkoutMock.Verify(
            x => x.SwitchBranch(authenticatedContext, targetBranch, It.IsAny<CancellationToken>()),
            Times.Once
        );
    }

    [Theory]
    [InlineData("ttd", "apps-test", null)]
    [InlineData("ttd", "apps-test", "")]
    [InlineData("ttd", "apps-test", "   ")]
    public async Task CheckoutBranch_EmptyBranchName_ReturnsBadRequest(string org, string repo, string branchName)
    {
        // Arrange
        string uri = $"{VersionPrefix}/repo/{org}/{repo}/checkout";

        var request = new CheckoutBranchRequest { BranchName = branchName };
        using var content = new StringContent(
            JsonSerializer.Serialize(request, JsonSerializerOptions),
            Encoding.UTF8,
            "application/json"
        );

        // Act
        using HttpResponseMessage response = await HttpClient.PostAsync(uri, content);

        // Assert
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        _checkoutMock.Verify(
            x =>
                x.SwitchBranch(
                    It.IsAny<AltinnAuthenticatedRepoEditingContext>(),
                    It.IsAny<string>(),
                    It.IsAny<CancellationToken>()
                ),
            Times.Never
        );
    }

    [Fact]
    public async Task CheckoutBranch_BranchNotFound_ReturnsError()
    {
        // Arrange
        string org = "ttd";
        string repo = "apps-test";
        string branchName = "non-existing-branch";
        string uri = $"{VersionPrefix}/repo/{org}/{repo}/checkout";
        AltinnAuthenticatedRepoEditingContext authenticatedContext =
            AltinnAuthenticatedRepoEditingContext.FromOrgRepoDeveloperToken(
                org,
                repo,
                TestUser,
                TestAuthHandlerTokenValue
            );

        _checkoutMock
            .Setup(x =>
                x.SwitchBranch(
                    It.IsAny<AltinnAuthenticatedRepoEditingContext>(),
                    It.IsAny<string>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .ThrowsAsync(new LibGit2Sharp.NotFoundException("Branch not found"));

        var request = new CheckoutBranchRequest { BranchName = branchName };
        using var content = new StringContent(
            JsonSerializer.Serialize(request, JsonSerializerOptions),
            Encoding.UTF8,
            "application/json"
        );

        // Act
        using HttpResponseMessage response = await HttpClient.PostAsync(uri, content);

        // Assert
        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        _checkoutMock.Verify(
            x => x.SwitchBranch(authenticatedContext, branchName, It.IsAny<CancellationToken>()),
            Times.Once
        );
    }
}
