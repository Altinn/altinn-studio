using System.Diagnostics.Metrics;
using Microsoft.AspNetCore.DataProtection;
using OpenTelemetry;
using OpenTelemetry.Metrics;
using OpenTelemetry.Trace;

// Stands in for a forms app on runtime version 9: in the e2e tests, and as ttd/kjor-test in a real environment, which
// `make -C charts/app sync-test-app` copies it to. It starts only once it has written where an app writes, a temporary
// file and a data protection key, so a pod that becomes ready shows that the chart lets it. Its page at /{org}/{app}/
// shows what the runtime gave it, so that a release in a real environment can be checked by opening it.
var builder = WebApplication.CreateBuilder(args);
var keys =
    Environment.GetEnvironmentVariable("ALTINN_KEYS_DIRECTORY")
    ?? throw new InvalidOperationException("ALTINN_KEYS_DIRECTORY is not set");
builder.Services.AddDataProtection().PersistKeysToFileSystem(new DirectoryInfo(keys));
builder.Services.AddHttpClient();

// Telemetry as an app sends it, configured by the runtime's OTEL_* startup values, which the SDK reads: requests and
// calls as traces and metrics, logs, and a metric from the app's own meter, named after the app as the app libraries
// name theirs. Without an endpoint, as outside a cluster, the exporter sends to localhost and fails quietly.
string serviceName = Environment.GetEnvironmentVariable("OTEL_SERVICE_NAME") ?? "stand-in";
var meter = new Meter(serviceName);
Counter<long> pageViews = meter.CreateCounter<long>("stand_in.page.views", description: "Views of the page");
builder
    .Services.AddOpenTelemetry()
    .WithTracing(tracing =>
        tracing
            .AddAspNetCoreInstrumentation(options =>
                options.Filter = context => !context.Request.Path.StartsWithSegments("/health")
            )
            .AddHttpClientInstrumentation()
    )
    .WithMetrics(metrics => metrics.AddMeter(serviceName).AddAspNetCoreInstrumentation().AddHttpClientInstrumentation())
    .WithLogging(logging => { }, options => options.IncludeFormattedMessage = true)
    .UseOtlpExporter();

var app = builder.Build();
File.WriteAllText(Path.GetTempFileName(), "written");
app.Services.GetRequiredService<IDataProtectionProvider>().CreateProtector("e2e").Protect("written");
foreach (string check in new[] { "startup", "ready", "live" })
{
    app.MapGet($"/health/{check}", () => "Healthy");
}

// The names go into the paths of requests to the platform, which the proxy sends with the app's key and token, so they
// are only what an org or app name can be.
app.MapGet(
    "/{org:regex(^[a-z0-9-]+$)}/{app:regex(^[a-z0-9-]+$)}/",
    async (
        string org,
        string app,
        HttpRequest request,
        IHttpClientFactory clients,
        ILogger<Report> logger,
        CancellationToken cancellationToken
    ) =>
    {
        Report report = await Report.Create(org, app, keys, clients.CreateClient(), cancellationToken);
        pageViews.Add(1);
        logger.LogInformation("Showed the page of {Org}/{App}", org, app);
        return request.Query["format"] == "json"
            ? Results.Json(report)
            : Results.Content(ReportPage.Render(report), "text/html; charset=utf-8");
    }
);
app.Run();
