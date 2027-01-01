using System;
using System.Net;
using System.Net.Http;
using System.Net.Mime;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Altinn.Studio.Designer.Clients.Interfaces;
using Altinn.Studio.Designer.Configuration;
using Altinn.Studio.Designer.Exceptions.SourceControl;
using Altinn.Studio.Designer.Filters.Git;
using Altinn.Studio.Designer.Hubs.Sync;
using Altinn.Studio.Designer.Models;
using Altinn.Studio.Designer.Models.Checkouts;
using Altinn.Studio.Designer.Services.Interfaces.Checkouts;
using Designer.Tests.Controllers.ApiTests;
using Designer.Tests.Mocks;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using Xunit;

namespace Designer.Tests.Controllers.RepositoryController;

public class CommitAndPushRepoTests
    : DesignerEndpointsTestsBase<CommitAndPushRepoTests>,
        IClassFixture<WebApplicationFactory<Program>>
{
    private const string VersionPrefix = "/designer/api/repos";

    private readonly Mock<IRepoCheckout> _checkoutMock = new();
    private readonly AltinnAuthenticatedRepoEditingContext _context =
        AltinnAuthenticatedRepoEditingContext.FromOrgRepoDeveloperToken(
            "ttd",
            "apps-test",
            "testUser",
            "test-access-token-for-git-operations"
        );
    private readonly Mock<IHubContext<SyncHub, ISyncClient>> _syncHubContextMock = new();
    private readonly Mock<IHubClients<ISyncClient>> _hubClientsMock = new();
    private readonly Mock<ISyncClient> _syncClientMock = new();

    public CommitAndPushRepoTests(WebApplicationFactory<Program> factory)
        : base(factory) { }

    protected override void ConfigureTestServices(IServiceCollection services)
    {
        base.ConfigureTestServices(services);
        services.Configure<ServiceRepositorySettings>(c => c.RepositoryLocation = TestRepositoriesLocation);
        services.AddSingleton<IGiteaClient, IGiteaClientMock>();

        _hubClientsMock.Setup(x => x.Group("testUser")).Returns(_syncClientMock.Object);
        _syncHubContextMock.Setup(x => x.Clients).Returns(_hubClientsMock.Object);

        services.AddSingleton(_checkoutMock.Object);
        services.AddSingleton(_syncHubContextMock.Object);
    }

    [Fact]
    public async Task CommitAndPushRepo_WhenGiteaRefusesThePush_RespondsConflictWithItsErrorCode()
    {
        SetUpShare(new ShareResult.Rejected("protected branch"));

        using HttpResponseMessage response = await Share();

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Contains(GitErrorCodes.PushRefused, await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task CommitAndPushRepo_WhenOthersChangedTheSameLines_RespondsConflictWithItsErrorCode()
    {
        SetUpShare(new ShareResult.Conflict(["App/ui/layouts/default.json"]));

        using HttpResponseMessage response = await Share();

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Contains(GitErrorCodes.NonFastForwardError, await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task CommitAndPushRepo_WhenTheCheckoutIsBusy_RespondsConflictWithItsErrorCode()
    {
        _checkoutMock
            .Setup(x => x.Share(_context, "test commit", It.IsAny<CancellationToken>()))
            .ThrowsAsync(new CheckoutBusyException("busy", new TimeoutException()));

        using HttpResponseMessage response = await Share();

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Contains(GitErrorCodes.CheckoutBusy, await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task CommitAndPushRepo_WithChangesFromOthers_EmitsSyncEventsForTheirFiles()
    {
        SetUpShare(new ShareResult.Shared(["App/config/applicationmetadata.json", "App/ui/layouts/default.json"]));

        using HttpResponseMessage response = await Share();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        _syncClientMock.Verify(
            x =>
                x.FileSyncSuccess(
                    new SyncSuccess(new Source("applicationmetadata.json", "App/config/applicationmetadata.json"))
                ),
            Times.Once
        );
        _syncClientMock.Verify(
            x => x.FileSyncSuccess(new SyncSuccess(new Source("default.json", "App/ui/layouts/default.json"))),
            Times.Once
        );
    }

    [Fact]
    public async Task CommitAndPushRepo_WithNothingToShare_RespondsOk()
    {
        SetUpShare(new ShareResult.NothingToShare());

        using HttpResponseMessage response = await Share();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        _syncClientMock.VerifyNoOtherCalls();
    }

    private void SetUpShare(ShareResult result) =>
        _checkoutMock.Setup(x => x.Share(_context, "test commit", It.IsAny<CancellationToken>())).ReturnsAsync(result);

    private async Task<HttpResponseMessage> Share()
    {
        // As the frontend sends it.
        using StringContent content = new(
            """{ "message": "test commit", "org": "ttd", "repository": "apps-test" }""",
            Encoding.UTF8,
            MediaTypeNames.Application.Json
        );
        return await HttpClient.PostAsync($"{VersionPrefix}/repo/ttd/apps-test/commit-and-push", content);
    }
}
