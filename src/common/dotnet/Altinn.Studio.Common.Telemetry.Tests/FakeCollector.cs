using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Altinn.Studio.Common.Telemetry.Tests;

/// <summary>
/// An OTLP/HTTP endpoint that keeps what it receives. Kestrel binds port 0 and keeps the port it gets, so the endpoint
/// is never one another process could have taken in the meantime.
/// </summary>
internal sealed class FakeCollector : IDisposable
{
    private readonly WebApplication _app;
    private readonly ConcurrentQueue<(string Path, byte[] Body)> _requests = new();

    public FakeCollector()
    {
        WebApplicationBuilder builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();
        // ASP.NET Core traces requests with these. Names no service listens to keep the collector's own requests out
        // of the service's traces.
        builder.Services.AddSingleton(new ActivitySource(nameof(FakeCollector)));
        builder.Services.AddSingleton(new DiagnosticListener(nameof(FakeCollector)));

        _app = builder.Build();
        _app.Run(async context =>
        {
            using var body = new MemoryStream();
            await context.Request.Body.CopyToAsync(body);
            _requests.Enqueue((context.Request.Path.Value ?? "", body.ToArray()));
            context.Response.StatusCode = StatusCodes.Status200OK;
        });
        _app.Start();
        Endpoint = new Uri(_app.Urls.Single());
    }

    public Uri Endpoint { get; }

    /// <summary>
    /// Whether an export to the path, such as <c>/v1/traces</c>, contains the text, such as a span's name or an
    /// attribute's key.
    /// </summary>
    public bool Received(string path, string text) =>
        _requests.Any(request =>
            request.Path == path && Encoding.UTF8.GetString(request.Body).Contains(text, StringComparison.Ordinal)
        );

    public bool ReceivedAny => !_requests.IsEmpty;

    public void Dispose()
    {
        _app.StopAsync().GetAwaiter().GetResult();
        _app.DisposeAsync().AsTask().GetAwaiter().GetResult();
    }
}
