using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using OpenTelemetry.Metrics;
using Xunit;

namespace Altinn.Studio.Common.Telemetry.Tests;

public sealed class RequestTelemetryTests
{
    [Fact]
    public async Task Requests_AreTracedWithTheirRouteAndCalls()
    {
        await using TestService service = await StartAsync();

        await GetAsync(service, "/items/7");

        Activity server = await SpanAsync(service, span => span.GetTagItem("url.path") is "/items/7");
        Assert.Equal(ActivityKind.Server, server.Kind);
        Assert.Equal("Microsoft.AspNetCore", server.Source.Name);
        Assert.Equal("GET /items/{id}", server.DisplayName);
        Assert.Equal("/items/{id}", server.GetTagItem("http.route"));
        Assert.Equal(200, server.GetTagItem("http.response.status_code"));
        Activity client = await SpanAsync(service, span => span.Kind == ActivityKind.Client);
        Assert.Equal("System.Net.Http", client.Source.Name);
        Assert.Equal(server.SpanId, client.ParentSpanId);
        Assert.Equal(200, client.GetTagItem("http.response.status_code"));
        Assert.EndsWith("/plain?*", client.GetTagItem("url.full") as string, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Requests_KeepTheNamesInTheQueryButNotTheValues()
    {
        await using TestService service = await StartAsync();

        await GetAsync(service, "/plain?token=secret&flag&sig=signature&empty=");

        Activity server = await SpanAsync(service, span => span.Kind == ActivityKind.Server);
        Assert.Equal("token=Redacted&flag&sig=Redacted&empty=Redacted", server.GetTagItem("url.query"));
    }

    [Fact]
    public async Task Requests_ContinueAnUnsampledCallersTrace()
    {
        await using TestService service = await StartAsync();
        var traceId = ActivityTraceId.CreateRandom();

        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(service.Url, "/plain"));
        request.Headers.Add("traceparent", $"00-{traceId}-{ActivitySpanId.CreateRandom()}-00");
        await SendAsync(service, request);

        Activity server = await SpanAsync(service, span => span.Kind == ActivityKind.Server);
        Assert.Equal(traceId, server.TraceId);
    }

    [Fact]
    public async Task Probes_StayOutOfTracesAndRequestMetricsWithEverythingTheyDo()
    {
        await using TestService service = await StartAsync();

        await GetAsync(service, "/health/ready");
        await GetAsync(service, "/plain");

        Activity server = await SpanAsync(service, span => span.Kind == ActivityKind.Server);
        Assert.Equal("/plain", server.GetTagItem("url.path"));
        Assert.DoesNotContain(service.Spans, span => span.Source == TestService.Source);
        Assert.Equal(["/plain"], await RequestRoutesAsync(service));
    }

    [Fact]
    public async Task Probes_StayOutOfTracesAndRequestMetricsWhenAnEarlierStartupFilterAnswersThem()
    {
        await using TestService service = await TestService.StartAsync(
            configureApp: app => app.MapGet("/plain", () => "plain"),
            configureServices: services => services.AddSingleton<IStartupFilter, AnswerProbes>().AddHealthChecks()
        );

        await GetAsync(service, "/health/startup");
        await GetAsync(service, "/plain");

        Activity server = await SpanAsync(service, span => span.Kind == ActivityKind.Server);
        Assert.Equal("/plain", server.GetTagItem("url.path"));
        Assert.Equal(["/plain"], await RequestRoutesAsync(service));
    }

    [Fact]
    public async Task ExcludedRequests_StayOutOfTracesOnly()
    {
        await using TestService service = await StartAsync(exclude: request =>
            request.Path.StartsWithSegments("/plain", StringComparison.Ordinal)
        );

        await GetAsync(service, "/plain");
        await GetAsync(service, "/items/7");

        Assert.Equal(
            ["/items/7"],
            (await SpansAsync(service, 1, span => span.Kind == ActivityKind.Server)).Select(span =>
                span.GetTagItem("url.path")
            )
        );
        Assert.Equal(["/items/{id}", "/plain"], await RequestRoutesAsync(service));
    }

    [Fact]
    public async Task Enrichment_SeesTheHandledRequest()
    {
        var enriched = new List<(string? Path, int Status)>();
        await using TestService service = await StartAsync(
            enrich: (span, context) =>
            {
                enriched.Add((context.Request.Path.Value, context.Response.StatusCode));
                span.SetTag("test.enriched", true);
            }
        );

        await GetAsync(service, "/items/7");
        await GetAsync(service, "/fail");
        await GetAsync(service, "/health/live");

        List<Activity> servers = await SpansAsync(service, 3, span => span.Kind == ActivityKind.Server);
        Assert.All(servers, span => Assert.Equal(true, span.GetTagItem("test.enriched")));
        Assert.Contains(("/items/7", 200), enriched);
        Assert.Contains(("/fail", 500), enriched);
        Assert.DoesNotContain(enriched, request => request.Path == "/health/live");
    }

    [Fact]
    public async Task FailedRequests_HaveAnErrorTypeAndNoExceptionEvent()
    {
        await using TestService service = await StartAsync();

        await GetAsync(service, "/fail");

        Activity server = await SpanAsync(service, span => span.Kind == ActivityKind.Server);
        Assert.Equal(ActivityStatusCode.Error, server.Status);
        Assert.Equal("500", server.GetTagItem("error.type"));
        Assert.Empty(server.Events);
    }

    // Answers probes ahead of the app's pipeline, as the App backend does.
    private sealed class AnswerProbes : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) =>
            app =>
            {
                app.UseHealthChecks("/health/startup");
                next(app);
            };
    }

    private static Task<TestService> StartAsync(
        Func<HttpRequest, bool>? exclude = null,
        Action<Activity, HttpContext>? enrich = null
    ) =>
        TestService.StartAsync(
            options => new AltinnStudioOpenTelemetryOptions
            {
                InstrumentationName = options.InstrumentationName,
                ExcludeRequestFromTraces = exclude,
                EnrichRequestSpan = enrich,
            },
            configureApp: app =>
            {
                app.UseExceptionHandler(handler =>
                    handler.Run(context =>
                    {
                        context.Response.StatusCode = StatusCodes.Status500InternalServerError;
                        return Task.CompletedTask;
                    })
                );
                app.MapGet("/plain", () => "plain");
                app.MapGet("/items/{id}", async (int id, HttpContext context) => await CallPlainAsync(context, id));
                app.MapGet(
                    "/health/ready",
                    () =>
                    {
                        using Activity? check = TestService.Source.StartActivity("check");
                        return "ready";
                    }
                );
                app.MapGet("/health/live", () => "live");
                app.MapGet("/fail", string () => throw new InvalidOperationException("Failed"));
            }
        );

    private static async Task<int> CallPlainAsync(HttpContext context, int id)
    {
        using var client = new HttpClient();
        await client.GetStringAsync(new Uri($"{context.Request.Scheme}://{context.Request.Host}/plain?token=secret"));
        return id;
    }

    private static async Task GetAsync(TestService service, string path)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(service.Url, path));
        await SendAsync(service, request);
    }

    // Sent without tracing, so that the test's own client spans don't count.
    private static async Task SendAsync(TestService service, HttpRequestMessage request)
    {
        using var client = new HttpClient(new SocketsHttpHandler { ActivityHeadersPropagator = null });
        using (OpenTelemetry.SuppressInstrumentationScope.Begin())
        {
            using HttpResponseMessage response = await client.SendAsync(request);
            Assert.True(response.StatusCode is HttpStatusCode.OK or HttpStatusCode.InternalServerError);
        }
        // A request's span ends, and its duration is recorded, just after the client has the response.
        await Task.Delay(200);
        service.Flush();
    }

    private static async Task<Activity> SpanAsync(TestService service, Func<Activity, bool> match) =>
        Assert.Single(await SpansAsync(service, 1, match));

    private static async Task<List<Activity>> SpansAsync(TestService service, int count, Func<Activity, bool> match)
    {
        for (int attempt = 0; attempt < 50 && service.Spans.Count(match) < count; attempt++)
        {
            await Task.Delay(100);
        }
        return service.Spans.Where(match).ToList();
    }

    private static async Task<List<string?>> RequestRoutesAsync(TestService service)
    {
        await Task.Delay(200);
        service.Metrics.Clear();
        service.Flush();
        return service
            .MetricPoints("http.server.request.duration")
            .Select(point => Tag(point, "http.route"))
            .Order(StringComparer.Ordinal)
            .ToList();
    }

    private static string? Tag(MetricPoint point, string key)
    {
        foreach (KeyValuePair<string, object?> tag in point.Tags)
        {
            if (tag.Key == key)
            {
                return tag.Value?.ToString();
            }
        }
        return null;
    }
}
