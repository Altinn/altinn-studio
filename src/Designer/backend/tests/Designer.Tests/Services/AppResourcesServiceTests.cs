#nullable enable
using System;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Altinn.Studio.Designer.Services.Implementation;
using Altinn.Studio.Designer.Services.Interfaces;
using Moq;
using Xunit;

namespace Designer.Tests.Services;

public class AppResourcesServiceTests
{
    [Fact]
    public async Task GetApplicationMetadata_CancelledWhileFindingTheCluster_IsCancelled()
    {
        var environmentsService = new Mock<IEnvironmentsService>();
        environmentsService
            .Setup(service => service.GetAppClusterUri("ttd", "tt02", It.IsAny<CancellationToken>()))
            .Returns(
                async (string _, string _, CancellationToken cancellationToken) =>
                {
                    await Task.Delay(Timeout.Infinite, cancellationToken);
                    return new Uri("https://ttd.apps.tt02.altinn.no");
                }
            );
        using var httpClient = new HttpClient();
        var service = new AppResourcesService(httpClient, environmentsService.Object);
        using var cancellation = new CancellationTokenSource();

        Task pending = service.GetApplicationMetadata("ttd", "tt02", "app", cancellation.Token);
        await cancellation.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending.WaitAsync(TimeSpan.FromSeconds(10)));
    }
}
