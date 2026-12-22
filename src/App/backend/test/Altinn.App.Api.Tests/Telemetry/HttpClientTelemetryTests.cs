using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using Altinn.App.Core.Features;
using Microsoft.Extensions.DependencyInjection;
using OpenTelemetry;
using OpenTelemetry.Metrics;
using OpenTelemetry.Trace;

namespace Altinn.App.Api.Tests;

[Collection(nameof(ProbeTelemetryTests))]
public class HttpClientTelemetryTests
{
    [Fact]
    public async Task Outbound_request_carries_the_client_span_and_the_activity_baggage()
    {
        List<Activity> spans = [];
        List<Metric> metrics = [];
        await using var app = AppBuilder.Build(registerCustomAppServices: services =>
        {
            services.ConfigureOpenTelemetryTracerProvider(builder => builder.AddInMemoryExporter(spans));
            services.ConfigureOpenTelemetryMeterProvider(builder => builder.AddInMemoryExporter(metrics));
        });
        var traces = app.Services.GetRequiredService<TracerProvider>();
        var meters = app.Services.GetRequiredService<MeterProvider>();
        using var request = app
            .Services.GetRequiredService<Telemetry>()
            .ActivitySource.StartActivity("request", ActivityKind.Server);
        Assert.NotNull(request);
        var summary = RequestSpanSummary.Start(request);
        request.TraceStateString = "vendor=state";
        request.AddBaggage("local", "only");
        Baggage.SetBaggage("otel", "value");

        var headers = await ReceiveRequestHeaders();
        summary.Complete(request, 200, null);
        traces.ForceFlush();
        meters.ForceFlush();

        var client = Assert.Single(spans, span => span.Kind == ActivityKind.Client);
        Assert.Equal(request.TraceId, client.TraceId);
        Assert.Equal(request.SpanId, client.ParentSpanId);
        Assert.True(client.Recorded);
        Assert.Contains($"traceparent: {client.Id}", headers);
        Assert.Contains("tracestate: vendor=state", headers);
        // .NET propagates the baggage of Activity.Current, not OpenTelemetry's Baggage.Current.
        // .NET writes the pairs with spaces around "=", which W3C baggage allows.
        Assert.Contains(headers, header => header.Replace(" ", "", StringComparison.Ordinal) == "baggage:local=only");
        Assert.DoesNotContain(headers, header => header.Contains("otel=value", StringComparison.Ordinal));
        Assert.DoesNotContain(
            "private-value",
            Assert.IsType<string>(client.GetTagItem("url.full")),
            StringComparison.Ordinal
        );
        Assert.Equal(1, request.GetTagItem("altinn.app_lib.http.client.request.count"));
        Assert.Contains(
            metrics,
            metric => metric.MeterName == "System.Net.Http" && metric.Name == "http.client.request.duration"
        );
    }

    // A mock message handler would bypass HttpClient's instrumentation and header injection.
    private static async Task<List<string>> ReceiveRequestHeaders()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        using var client = new HttpClient(new SocketsHttpHandler { UseProxy = false });
        var call = client.GetAsync($"http://{listener.LocalEndpoint}/?key=private-value", timeout.Token);
        using var connection = await listener.AcceptTcpClientAsync(timeout.Token);
        using var stream = connection.GetStream();
        using var reader = new StreamReader(stream);
        List<string> headers = [];
        while (await reader.ReadLineAsync(timeout.Token) is { Length: > 0 } line)
            headers.Add(line);
        await stream.WriteAsync("HTTP/1.1 204 No Content\r\n\r\n"u8.ToArray(), timeout.Token);
        using var response = await call;
        response.EnsureSuccessStatusCode();
        return headers;
    }
}
