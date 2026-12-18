using System.Net;
using System.Threading.RateLimiting;
using Altinn.App.Api.Infrastructure.RateLimiting;
using Altinn.App.Api.Tests.Data;
using Altinn.App.Core.Features;
using Altinn.App.Core.Internal.Pdf;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Moq;
using Xunit.Abstractions;

namespace Altinn.App.Api.Tests.Controllers;

public class PdfControllerRateLimitTests : ApiTestBase
{
    private const string Org = "tdd";
    private const string App = "contributer-restriction";
    private const int InstanceOwnerPartyId = 500600;
    private static readonly Guid _instanceGuid = new("ace19a86-3468-40ee-9393-ee7e0c1ab768");

    public PdfControllerRateLimitTests(ITestOutputHelper outputHelper)
        : base(outputHelper) { }

    [Fact]
    public async Task Previews_Over_The_Limit_Are_Rejected_Across_Instances()
    {
        using HttpClient client = GetClient(permitLimit: 2);

        try
        {
            using HttpResponseMessage first = await client.GetAsync(PreviewUrl(_instanceGuid));
            using HttpResponseMessage second = await client.GetAsync(PreviewUrl(_instanceGuid));
            // Another instance shares the limit, so it is rejected before the instance is looked up
            using HttpResponseMessage otherInstance = await client.GetAsync(PreviewUrl(Guid.NewGuid()));

            Assert.Equal(HttpStatusCode.OK, first.StatusCode);
            Assert.Equal(HttpStatusCode.OK, second.StatusCode);
            Assert.Equal(HttpStatusCode.TooManyRequests, otherInstance.StatusCode);
            Assert.NotNull(otherInstance.Headers.RetryAfter);
            Assert.True(otherInstance.Headers.RetryAfter!.Delta > TimeSpan.Zero);
        }
        finally
        {
            TestData.DeleteInstanceAndData(Org, App, InstanceOwnerPartyId, _instanceGuid);
        }
    }

    [Fact]
    public async Task Previews_Are_Not_Limited_When_The_Limit_Is_Turned_Off()
    {
        using HttpClient client = GetClient(permitLimit: 0);

        try
        {
            for (int i = 0; i < 3; i++)
            {
                using HttpResponseMessage response = await client.GetAsync(PreviewUrl(_instanceGuid));
                Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            }
        }
        finally
        {
            TestData.DeleteInstanceAndData(Org, App, InstanceOwnerPartyId, _instanceGuid);
        }
    }

    [Fact]
    public async Task The_Limit_Uses_The_Configured_Settings_For_All_Instances()
    {
        PdfGeneratorSettings? settings = new ConfigurationBuilder()
            .AddInMemoryCollection(
                new Dictionary<string, string?>
                {
                    ["PdfGeneratorSettings:PreviewRateLimit:PermitLimit"] = "3",
                    ["PdfGeneratorSettings:PreviewRateLimit:Window"] = "00:00:30",
                    ["PdfGeneratorSettings:PreviewRateLimit:QueueLimit"] = "1",
                }
            )
            .Build()
            .GetSection(nameof(PdfGeneratorSettings))
            .Get<PdfGeneratorSettings>();
        var policy = new PdfPreviewRateLimiterPolicy(Options.Create(settings!));

        RateLimitPartition<string>[] partitions =
        [
            GetPartition(policy, Guid.NewGuid()),
            GetPartition(policy, Guid.NewGuid()),
        ];
        Assert.Single(partitions.Select(partition => partition.PartitionKey).Distinct());

        using var limiter = (ReplenishingRateLimiter)partitions[0].Factory(partitions[0].PartitionKey);
        Assert.Equal(TimeSpan.FromSeconds(30), limiter.ReplenishmentPeriod);
        Assert.Equal(3, limiter.GetStatistics()!.CurrentAvailablePermits);

        using RateLimitLease allPermits = limiter.AttemptAcquire(3);
        ValueTask<RateLimitLease> queued = limiter.AcquireAsync();
        ValueTask<RateLimitLease> overTheQueue = limiter.AcquireAsync();

        Assert.True(allPermits.IsAcquired);
        Assert.False(queued.IsCompleted);
        using RateLimitLease rejected = await overTheQueue;
        Assert.False(rejected.IsAcquired);
    }

    private HttpClient GetClient(int permitLimit)
    {
        TestData.PrepareInstance(Org, App, InstanceOwnerPartyId, _instanceGuid);
        var pdfGeneratorClient = new Mock<IPdfGeneratorClient>();
        pdfGeneratorClient
            .Setup(p =>
                p.GeneratePdf(
                    It.IsAny<Uri>(),
                    It.IsAny<string?>(),
                    It.IsAny<StorageAuthenticationMethod?>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(Array.Empty<byte>());
        OverrideServicesForThisTest = services =>
        {
            services.AddSingleton(pdfGeneratorClient.Object);
            services.Configure<PdfGeneratorSettings>(settings => settings.PreviewRateLimit.PermitLimit = permitLimit);
        };
        return GetRootedUserClient(Org, App, 1337, InstanceOwnerPartyId);
    }

    private static string PreviewUrl(Guid instanceGuid) =>
        $"{Org}/{App}/instances/{InstanceOwnerPartyId}/{instanceGuid}/pdf/preview";

    private static RateLimitPartition<string> GetPartition(PdfPreviewRateLimiterPolicy policy, Guid instanceGuid)
    {
        var httpContext = new DefaultHttpContext();
        httpContext.Request.RouteValues["instanceGuid"] = instanceGuid.ToString();
        return policy.GetPartition(httpContext);
    }
}
