using System;
using System.Collections.Concurrent;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading.Tasks;

namespace Altinn.Studio.Common.Telemetry.Tests;

/// <summary>
/// An OTLP/HTTP endpoint that keeps what it receives. It's an <see cref="HttpListener"/> rather than an ASP.NET Core
/// host, since the service's tracer provider would trace an ASP.NET Core host's requests too.
/// </summary>
internal sealed class FakeCollector : IDisposable
{
    private readonly HttpListener _listener = new();
    private readonly ConcurrentQueue<(string Path, byte[] Body)> _requests = new();
    private readonly Task _loop;

    public FakeCollector()
    {
        int port = FreePort();
        Endpoint = new Uri($"http://127.0.0.1:{port}");
        _listener.Prefixes.Add(Endpoint.ToString());
        _listener.Start();
        _loop = Task.Run(ListenAsync);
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
        _listener.Close();
        try
        {
            _loop.Wait(TimeSpan.FromSeconds(5));
        }
        catch (AggregateException)
        {
            // The listener throws when it's closed while waiting for a request.
        }
    }

    private async Task ListenAsync()
    {
        while (_listener.IsListening)
        {
            HttpListenerContext context;
            try
            {
                context = await _listener.GetContextAsync();
            }
            catch (Exception exception) when (exception is HttpListenerException or ObjectDisposedException)
            {
                return;
            }

            using var body = new MemoryStream();
            await context.Request.InputStream.CopyToAsync(body);
            _requests.Enqueue((context.Request.Url?.AbsolutePath ?? "", body.ToArray()));
            context.Response.StatusCode = 200;
            context.Response.Close();
        }
    }

    private static int FreePort()
    {
        using var socket = new TcpListener(IPAddress.Loopback, 0);
        socket.Start();
        return ((IPEndPoint)socket.LocalEndpoint).Port;
    }
}
