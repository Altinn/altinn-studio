using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Altinn.Studio.Designer.Enums;
using Altinn.Studio.Designer.Models;
using Altinn.Studio.Designer.Services.Interfaces.Checkouts;
using Designer.Tests.Controllers.ApiTests;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using Xunit;

namespace Designer.Tests.Controllers.RepositoryController;

public class DeleteBranchTests
    : DesignerEndpointsTestsBase<DeleteBranchTests>,
        IClassFixture<WebApplicationFactory<Program>>
{
    private readonly Mock<IRepoCheckout> _checkoutMock = new();
    private readonly AltinnAuthenticatedRepoEditingContext _context =
        AltinnAuthenticatedRepoEditingContext.FromOrgRepoDeveloperToken(
            "ttd",
            "apps-test",
            "testUser",
            "test-access-token-for-git-operations"
        );

    public DeleteBranchTests(WebApplicationFactory<Program> factory)
        : base(factory) { }

    protected override void ConfigureTestServices(IServiceCollection services)
    {
        base.ConfigureTestServices(services);
        services.AddSingleton(_checkoutMock.Object);
    }

    [Theory]
    [InlineData("feature/new-branch", DeleteBranchResult.Success, HttpStatusCode.NoContent)]
    [InlineData("master", DeleteBranchResult.DefaultBranchProtected, HttpStatusCode.BadRequest)]
    [InlineData("current-branch", DeleteBranchResult.CheckedOutBranchProtected, HttpStatusCode.BadRequest)]
    public async Task DeleteBranch_RespondsWithWhatCameOfIt(
        string branchName,
        DeleteBranchResult result,
        HttpStatusCode expectedStatusCode
    )
    {
        _checkoutMock
            .Setup(x => x.DeleteBranch(_context, branchName, It.IsAny<CancellationToken>()))
            .ReturnsAsync(result);

        using HttpResponseMessage response = await HttpClient.DeleteAsync(
            $"/designer/api/repos/repo/ttd/apps-test/branches/{branchName}"
        );

        Assert.Equal(expectedStatusCode, response.StatusCode);
        _checkoutMock.Verify(x => x.DeleteBranch(_context, branchName, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task DeleteBranch_InvalidBranchName_ReturnsBadRequest()
    {
        using HttpResponseMessage response = await HttpClient.DeleteAsync(
            "/designer/api/repos/repo/ttd/apps-test/branches/not%20valid"
        );

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        _checkoutMock.VerifyNoOtherCalls();
    }
}
