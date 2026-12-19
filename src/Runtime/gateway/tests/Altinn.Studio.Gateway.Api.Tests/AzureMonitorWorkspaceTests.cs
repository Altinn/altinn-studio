using Altinn.Studio.Gateway.Api.Clients.MetricsClient;
using Altinn.Studio.Gateway.Api.Settings;
using Altinn.Studio.Gateway.Api.Telemetry;
using Azure.Monitor.Query.Logs.Models;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Altinn.Studio.Gateway.Api.Tests;

public sealed class AzureMonitorWorkspaceTests
{
    private const string SubscriptionId = "00000000-0000-0000-0000-000000000000";

    private const string LegacyWorkspace =
        $"/subscriptions/{SubscriptionId}/resourceGroups/monitor-ttd-tt02-rg/providers/Microsoft.OperationalInsights/workspaces/application-ttd-tt02-law";

    private const string ProductsWorkspace =
        $"/subscriptions/{SubscriptionId}/resourceGroups/ttd-tt02-monitor-rg/providers/Microsoft.OperationalInsights/workspaces/ttd-tt02-products-law";

    private static readonly LogsTableColumn[] _columns =
    [
        LogsQueryModelFactory.LogsTableColumn("AppRoleName", LogsColumnType.String),
        LogsQueryModelFactory.LogsTableColumn("OperationName", LogsColumnType.String),
        LogsQueryModelFactory.LogsTableColumn("Count", LogsColumnType.Long),
    ];

    [Fact]
    public async Task Query_ReadsTheLegacyWorkspace()
    {
        var logsQueryClient = new StubLogsQueryClient(_columns, _ => []);
        var metricsClient = CreateAzureMonitorClient(logsQueryClient, productsApplicationInsights: false);

        await metricsClient.GetFailedRequests(60, TestContext.Current.CancellationToken);

        Assert.Equal([LegacyWorkspace], Assert.Single(logsQueryClient.Workspaces));
    }

    [Fact]
    public async Task Query_WithProductsApplicationInsights_ReadsTheProductsAndLegacyWorkspaces()
    {
        var logsQueryClient = new StubLogsQueryClient(_columns, _ => []);
        var metricsClient = CreateAzureMonitorClient(logsQueryClient, productsApplicationInsights: true);

        await metricsClient.GetFailedRequests(60, TestContext.Current.CancellationToken);

        Assert.Equal([ProductsWorkspace, LegacyWorkspace], Assert.Single(logsQueryClient.Workspaces));
    }

    [Theory]
    [InlineData(false, "/resourceGroups/monitor-ttd-tt02-rg/providers/Microsoft.Insights/components/ttd-tt02-ai")]
    [InlineData(
        true,
        "/resourceGroups/ttd-tt02-monitor-rg/providers/Microsoft.Insights/components/ttd-tt02-products-ai"
    )]
    public void GetLogsUrl_OpensTheApplicationInsightsResourceTheAppsSendTo(
        bool productsApplicationInsights,
        string resourcePath
    )
    {
        var metricsClient = CreateAzureMonitorClient(
            new StubLogsQueryClient(_columns, _ => []),
            productsApplicationInsights
        );

        var url = metricsClient.GetLogsUrl(
            SubscriptionId,
            "ttd",
            "tt02",
            ["app-a"],
            "failed_process_next_requests",
            DateTimeOffset.UnixEpoch,
            DateTimeOffset.UnixEpoch.AddHours(1)
        );

        Assert.Contains(
            Uri.EscapeDataString($"/subscriptions/{SubscriptionId}{resourcePath}"),
            url.AbsoluteUri,
            StringComparison.Ordinal
        );
    }

    private static AzureMonitorClient CreateAzureMonitorClient(
        StubLogsQueryClient logsQueryClient,
        bool productsApplicationInsights
    ) =>
        new(
            new StaticOptionsMonitor<GatewayContext>(
                new GatewayContext
                {
                    AzureSubscriptionId = SubscriptionId,
                    ServiceOwner = "ttd",
                    Environment = "tt02",
                }
            ),
            new StaticOptionsMonitor<MetricsClientSettings>(
                new MetricsClientSettings
                {
                    Provider = MetricsClientSettings.MetricsClientProvider.AzureMonitor,
                    ProductsApplicationInsights = productsApplicationInsights,
                }
            ),
            logsQueryClient,
            new GatewayMetrics(TestMeterFactory.Shared),
            NullLogger<AzureMonitorClient>.Instance
        );

    private sealed class StaticOptionsMonitor<T>(T currentValue) : IOptionsMonitor<T>
    {
        public T CurrentValue => currentValue;

        public T Get(string? name) => currentValue;

        public IDisposable? OnChange(Action<T, string?> listener) => null;
    }
}
