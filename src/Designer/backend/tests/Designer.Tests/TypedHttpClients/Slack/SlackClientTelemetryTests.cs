using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Net.Http;
using System.Threading.Tasks;
using Altinn.Studio.Designer.Telemetry;
using Altinn.Studio.Designer.TypedHttpClients.Slack;
using OpenTelemetry;
using OpenTelemetry.Trace;
using WireMock.RequestBuilders;
using WireMock.ResponseBuilders;
using WireMock.Server;
using Xunit;

namespace Designer.Tests.TypedHttpClients.Slack;

public class SlackClientTelemetryTests : IDisposable
{
    private const string WebhookPath = "/services/T000/B000/webhook-secret";

    private readonly WireMockServer _server = WireMockServer.Start();

    [Fact]
    public async Task SendMessageAsync_RecordsWebhookUrlWithoutPath()
    {
        _server
            .Given(Request.Create().WithPath(WebhookPath).UsingPost())
            .RespondWith(Response.Create().WithStatusCode(200));
        var spans = new List<Activity>();
        using (TracerProvider tracerProvider = BuildTracerProvider(spans))
        {
            using var httpClient = new HttpClient();
            var slackClient = new SlackClient(httpClient);

            await slackClient.SendMessageAsync(new Uri(_server.Url + WebhookPath), new SlackMessage { Text = "test" });
        }

        Activity span = Assert.Single(spans, IsRequestToServer);
        Assert.Equal(_server.Url + "/REDACTED", span.GetTagItem("url.full"));
        Assert.DoesNotContain(
            span.TagObjects,
            tag => tag.Value?.ToString()?.Contains("webhook-secret", StringComparison.Ordinal) == true
        );
    }

    [Fact]
    public async Task OtherRequests_KeepTheirUrlPath()
    {
        _server
            .Given(Request.Create().WithPath(WebhookPath).UsingPost())
            .RespondWith(Response.Create().WithStatusCode(200));
        _server
            .Given(Request.Create().WithPath("/api/status").UsingGet())
            .RespondWith(Response.Create().WithStatusCode(200));
        var spans = new List<Activity>();
        using (TracerProvider tracerProvider = BuildTracerProvider(spans))
        {
            using var httpClient = new HttpClient();
            await new SlackClient(httpClient).SendMessageAsync(
                new Uri(_server.Url + WebhookPath),
                new SlackMessage { Text = "test" }
            );
            using HttpResponseMessage response = await httpClient.GetAsync(_server.Url + "/api/status");
        }

        Assert.Contains(spans, span => span.GetTagItem("url.full") is string url && url == _server.Url + "/api/status");
    }

    // The span processor as the service registers it, with the HTTP client's built-in tracing.
    private static TracerProvider BuildTracerProvider(List<Activity> spans) =>
        Sdk.CreateTracerProviderBuilder()
            .AddSource("System.Net.Http")
            .AddProcessor(new SecretUrlPath.Processor())
            .AddInMemoryExporter(spans)
            .Build();

    // The tracer provider sees every HTTP client call in the test process, including other tests' calls.
    private bool IsRequestToServer(Activity span) =>
        span.GetTagItem("url.full") is string url && url.StartsWith(_server.Url, StringComparison.Ordinal);

    public void Dispose() => _server.Stop();
}
