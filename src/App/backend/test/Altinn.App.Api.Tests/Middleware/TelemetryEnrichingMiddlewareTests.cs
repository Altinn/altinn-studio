using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using Altinn.App.Api.Tests.Data;
using Altinn.App.Core.Constants;
using Altinn.App.Core.Features;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.DependencyInjection;
using Xunit.Abstractions;

namespace Altinn.App.Api.Tests.Middleware;

[Collection(nameof(ProbeTelemetryTests))]
public class TelemetryEnrichingMiddlewareTests : ApiTestBase
{
    public TelemetryEnrichingMiddlewareTests(ITestOutputHelper outputHelper)
        : base(outputHelper) { }

    private (TelemetrySink Telemetry, Func<Task> Request) AnalyzeTelemetry(
        string token,
        bool includeTraceContext = false,
        bool includePdfHeader = false
    )
    {
        this.OverrideServicesForThisTest = (services) =>
        {
            services.AddTelemetrySink(
                additionalActivitySources: source => source.Name == "Microsoft.AspNetCore",
                additionalMeters: source => source.Name == "Microsoft.AspNetCore.Hosting"
            );
        };

        string org = "tdd";
        string app = "contributer-restriction";

        HttpClient client = GetRootedClient(org, app, includeTraceContext);
        var telemetry = this.Services.GetRequiredService<TelemetrySink>();

        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(AuthorizationSchemes.Bearer, token);
        if (includePdfHeader)
            client.DefaultRequestHeaders.Add("X-Altinn-IsPdf", "true");

        return (telemetry, async () => await client.GetStringAsync($"/{org}/{app}/api/v1/applicationmetadata"));
    }

    [Fact]
    public async Task Request_span_counts_http_calls_even_when_authorization_rejects_the_request()
    {
        OverrideServicesForThisTest = services =>
        {
            services.AddTelemetrySink(additionalActivitySources: source =>
                source.Name is "Microsoft.AspNetCore" or "System.Net.Http"
            );
            services.AddSingleton<IAuthorizationHandler, UnavailableDecisionService>();
        };
        using var client = GetRootedUserClient("tdd", "contributer-restriction");
        var telemetry = Services.GetRequiredService<TelemetrySink>();

        using var response = await client.GetAsync($"/tdd/contributer-restriction/instances/500600/{Guid.NewGuid()}");
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var request = Assert.Single(await telemetry.WaitForServerActivity(cancellationToken: timeout.Token));
        var decision = Assert.Single(telemetry.CapturedActivities, a => a.Kind == ActivityKind.Client);
        Assert.Equal(request.TraceId, decision.TraceId);
        Assert.Equal(1, request.GetTagItem("altinn.app_lib.http.client.request.count"));
        Assert.Null(request.GetTagItem("error.type"));
    }

    private sealed class UnavailableDecisionService : IAuthorizationHandler
    {
        public async Task HandleAsync(AuthorizationHandlerContext context)
        {
            // Fail at connect so the real HttpClient instrumentation runs without opening a socket.
            using var client = new HttpClient(
                new SocketsHttpHandler
                {
                    UseProxy = false,
                    ConnectCallback = static (_, _) => ValueTask.FromException<Stream>(new IOException("Unavailable")),
                }
            );
            await Assert.ThrowsAsync<HttpRequestException>(() => client.GetAsync("http://decision.invalid/"));
            context.Fail();
        }
    }

    [Fact]
    public async Task Request_Span_Has_The_Instance_From_The_Route()
    {
        OverrideServicesForThisTest = services =>
            services.AddTelemetrySink(
                additionalActivitySources: source => source.Name == "Microsoft.AspNetCore",
                additionalMeters: source => source.Name == "Microsoft.AspNetCore.Hosting"
            );
        const string org = "tdd";
        const string app = "contributer-restriction";
        const int partyId = 500600;
        var instanceGuid = new Guid("6e1e7e1e-0b5e-4a11-9c3e-7e1e3e7e1e01");
        TestData.PrepareInstance(org, app, partyId, instanceGuid);
        try
        {
            using var client = GetRootedUserClient(org, app, partyId: partyId);
            var telemetry = Services.GetRequiredService<TelemetrySink>();

            using var response = await client.GetAsync($"/{org}/{app}/instances/{partyId}/{instanceGuid}");
            Assert.True(response.IsSuccessStatusCode);
            await telemetry.WaitForServerActivity();

            var activity = Assert.Single(telemetry.CapturedActivities, a => a.Kind == ActivityKind.Server);
            Assert.Equal(instanceGuid, activity.GetTagItem(Telemetry.Labels.InstanceGuid));
            Assert.Equal(partyId, activity.GetTagItem(Telemetry.Labels.InstanceOwnerPartyId));
        }
        finally
        {
            TestData.DeleteInstanceAndData(org, app, partyId, instanceGuid);
        }
    }

    [Fact]
    public async Task Should_Have_Root_AspNetCore_Trace_Org()
    {
        var org = Guid.NewGuid().ToString();
        string token = TestAuthentication.GetServiceOwnerToken();

        var (telemetry, request) = AnalyzeTelemetry(token);
        await request();
        await telemetry.WaitForServerTelemetry();

        var activities = telemetry.CapturedActivities;
        var activity = Assert.Single(activities, a => a.Kind == ActivityKind.Server);
        Assert.True(activity.IsAllDataRequested);
        Assert.True(activity.Recorded);
        Assert.Equal("Microsoft.AspNetCore", activity.Source.Name);
        Assert.Null(activity.Parent);
        Assert.Null(activity.ParentId);
        Assert.Equal(default, activity.ParentSpanId);

        await Verify(telemetry.GetSnapshot());
    }

    [Fact]
    public async Task Should_Have_Root_AspNetCore_Trace_User()
    {
        var partyId = Random.Shared.Next();
        var principal = TestAuthentication.GetUserPrincipal(10, partyId, 4);
        var token = JwtTokenMock.GenerateToken(principal, new TimeSpan(1, 1, 1));

        var (telemetry, request) = AnalyzeTelemetry(token);
        await request();
        await telemetry.WaitForServerTelemetry();

        var activities = telemetry.CapturedActivities;
        var activity = Assert.Single(activities, a => a.Kind == ActivityKind.Server);
        Assert.True(activity.IsAllDataRequested);
        Assert.True(activity.Recorded);
        Assert.Equal("Microsoft.AspNetCore", activity.Source.Name);
        Assert.Null(activity.Parent);
        Assert.Null(activity.ParentId);
        Assert.Equal(default, activity.ParentSpanId);

        await Verify(telemetry.GetSnapshot()).ScrubMember(Telemetry.Labels.UserPartyId);
    }

    [Fact]
    public async Task Should_Always_Be_A_Root_Trace()
    {
        var partyId = Random.Shared.Next();
        var principal = TestAuthentication.GetUserPrincipal(10, partyId, 4);
        var token = JwtTokenMock.GenerateToken(principal, new TimeSpan(1, 1, 1));

        var (telemetry, request) = AnalyzeTelemetry(token, includeTraceContext: true);
        using (var parentActivity = telemetry.Object.ActivitySource.StartActivity("TestParentActivity"))
        {
            Assert.NotNull(parentActivity);
            await request();
        }
        await telemetry.WaitForServerTelemetry();

        var activities = telemetry.CapturedActivities;
        var activity = Assert.Single(activities, a => a.Kind == ActivityKind.Server);
        Assert.True(activity.IsAllDataRequested);
        Assert.True(activity.Recorded);
        Assert.Equal("Microsoft.AspNetCore", activity.Source.Name);
        Assert.Null(activity.Parent);
        Assert.Null(activity.ParentId);
        Assert.Equal(default, activity.ParentSpanId);

        await Verify(telemetry.GetSnapshot()).ScrubMember(Telemetry.Labels.UserPartyId);
    }

    [Fact]
    public async Task Should_Always_Be_A_Root_Trace_Unless_Pdf()
    {
        var partyId = Random.Shared.Next();
        var principal = TestAuthentication.GetUserPrincipal(10, partyId, 4);
        var token = JwtTokenMock.GenerateToken(principal, new TimeSpan(1, 1, 1));

        var (telemetry, request) = AnalyzeTelemetry(token, includeTraceContext: true, includePdfHeader: true);
        ActivitySpanId parentSpanId;
        using (var parentActivity = telemetry.Object.ActivitySource.StartActivity("TestParentActivity"))
        {
            Assert.NotNull(parentActivity);
            parentSpanId = parentActivity.SpanId;
            await request();
        }
        await telemetry.WaitForServerTelemetry();

        var activities = telemetry.CapturedActivities;
        var activity = Assert.Single(activities, a => a.Kind == ActivityKind.Server);
        Assert.True(activity.IsAllDataRequested);
        Assert.True(activity.Recorded);
        Assert.Equal("Microsoft.AspNetCore", activity.Source.Name);
        Assert.NotNull(activity.ParentId);
        Assert.Equal(parentSpanId, activity.ParentSpanId);

        await Verify(telemetry.GetSnapshot()).ScrubMember(Telemetry.Labels.UserPartyId);
    }
}
