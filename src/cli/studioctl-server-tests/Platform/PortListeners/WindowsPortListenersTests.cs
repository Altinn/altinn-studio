using System.Net;
using System.Net.Sockets;
using Altinn.Studio.StudioctlServer.Platform.PortListeners;

namespace Studioctl.Tests.Platform.PortListeners;

public sealed class WindowsPortListenersTests
{
    [Theory]
    [InlineData(AddressFamily.InterNetwork)]
    [InlineData(AddressFamily.InterNetworkV6)]
    public async Task Get_OnlyReportsTheListenerWhileItIsOpen(AddressFamily family)
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Requires the Windows TCP table.");
        Assert.SkipWhen(family == AddressFamily.InterNetworkV6 && !Socket.OSSupportsIPv6, "Requires IPv6.");

        var cancellationToken = TestContext.Current.CancellationToken;
        var address = family == AddressFamily.InterNetwork ? IPAddress.Loopback : IPAddress.IPv6Loopback;
        using var listener = new TcpListener(address, 0);
        listener.Start();
        var endpoint = (IPEndPoint)listener.LocalEndpoint;

        using var client = new TcpClient(family);
        await client.ConnectAsync(endpoint, cancellationToken);
        using var accepted = await listener.AcceptTcpClientAsync(cancellationToken);
        var clientPort = Assert.IsType<IPEndPoint>(accepted.Client.RemoteEndPoint).Port;

        bool IsTestSocket(PortListener row) =>
            row.ProcessId == Environment.ProcessId && (row.Port == endpoint.Port || row.Port == clientPort);

        var source = new WindowsPortListeners();
        var found = Assert.Single(await source.Get(cancellationToken), IsTestSocket);
        Assert.Equal(endpoint.Port, found.Port);
        Assert.Equal(ListenerBindScope.Loopback, found.BindScope);

        // The accepted connection still uses the server port after the listener closes.
        listener.Stop();
        Assert.DoesNotContain(await source.Get(cancellationToken), IsTestSocket);
    }
}
