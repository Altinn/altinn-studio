using System.Net.Sockets;
using System.Text;

namespace Altinn.Studio.Observability.Proxy.Tests.Hosting;

public sealed class RequestFramingTests
{
    [Fact]
    public async Task ContentLengthWithTransferEncoding_IsForwardedByItsChunksAndEndsTheConnection()
    {
        // A request that announces its length twice is the start of request smuggling: a server in
        // front that frames it by Content-Length and one behind that frames it by Transfer-Encoding
        // disagree on where the next request starts. Kestrel frames it by Transfer-Encoding and closes
        // the connection after answering (ASP.NET Core 11, and servicing releases of 10), so whatever
        // follows on that connection is never read as a request of its own, and never forwarded.
        await using var downstream = await TestWebApplication.StartDownstreamAsync();
        await using var proxy = await TestWebApplication.StartProxyAsync(
            ProxyConfiguration.WithBothTokens(downstream.Address)
        );
        var uri = new Uri(proxy.Address);

        using var tcp = new TcpClient();
        await tcp.ConnectAsync(uri.Host, uri.Port, TestContext.Current.CancellationToken);
        await using var stream = tcp.GetStream();
        var requests =
            "POST /internal/observability/otlp/v1/logs HTTP/1.1\r\n"
            + $"Host: {uri.Authority}\r\n"
            + $"Authorization: Bearer {ProxyConfiguration.IngestToken}\r\n"
            + "Content-Type: application/x-protobuf\r\n"
            + "Content-Length: 4\r\n"
            + "Transfer-Encoding: chunked\r\n"
            + "\r\n"
            + "5\r\nhello\r\n0\r\n\r\n"
            + "POST /internal/observability/otlp/v1/traces HTTP/1.1\r\n"
            + $"Host: {uri.Authority}\r\n"
            + $"Authorization: Bearer {ProxyConfiguration.IngestToken}\r\n"
            + "Content-Length: 0\r\n"
            + "\r\n";
        await stream.WriteAsync(Encoding.ASCII.GetBytes(requests), TestContext.Current.CancellationToken);

        // To the end of the stream, which comes only if the proxy closes the connection; a connection
        // kept open fails the test at the timeout.
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));
        using var reader = new StreamReader(stream, Encoding.ASCII);
        var responses = await reader.ReadToEndAsync(timeout.Token);

        Assert.StartsWith("HTTP/1.1 200 ", responses, StringComparison.Ordinal);
        Assert.Contains("\r\nConnection: close\r\n", responses, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("\r\nX-Observed-Body-Length: 5\r\n", responses, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(1, responses.Split("HTTP/1.1 ").Length - 1);
        Assert.Single(downstream.ReceivedPaths);
    }
}
