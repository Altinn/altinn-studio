using Microsoft.AspNetCore.DataProtection;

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

var app = builder.Build();
File.WriteAllText(Path.GetTempFileName(), "written");
app.Services.GetRequiredService<IDataProtectionProvider>().CreateProtector("e2e").Protect("written");
app.MapGet("/health", () => "Healthy");

// The names go into the paths of requests to the platform, which the proxy sends with the app's key and token, so they
// are only what an org or app name can be.
app.MapGet(
    "/{org:regex(^[a-z0-9-]+$)}/{app:regex(^[a-z0-9-]+$)}/",
    async (
        string org,
        string app,
        HttpRequest request,
        IHttpClientFactory clients,
        CancellationToken cancellationToken
    ) =>
    {
        Report report = await Report.Create(org, app, keys, clients.CreateClient(), cancellationToken);
        return request.Query["format"] == "json"
            ? Results.Json(report)
            : Results.Content(ReportPage.Render(report), "text/html; charset=utf-8");
    }
);
app.Run();
