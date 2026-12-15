using ServiceLib.Tests.CoreConfig;

namespace ServiceLib.Tests.Manager;

[NotInParallel]
public class PacManagerTests
{
    [Test]
    public async Task StartAsync_ShouldBindOnlyToLoopbackAndServeWhileAnotherClientStalls()
    {
        var tempPacPath = Path.Combine(Path.GetTempPath(), $"v2rayn-pac-test-{Guid.NewGuid():N}.txt");
        await File.WriteAllTextAsync(tempPacPath, "function FindProxyForURL(url, host) { return \"__PROXY__\"; }");

        var config = CoreConfigTestFactory.CreateConfig(ECoreType.Xray);
        config.SystemProxyItem.CustomSystemProxyPacPath = tempPacPath;
        CoreConfigTestFactory.BindAppManagerConfig(config);

        var pacPort = GetUnusedLoopbackPort();
        const int httpPort = 10809;
        var pacManager = new PacManager();
        try
        {
            await pacManager.StartAsync(httpPort, pacPort);

            var listenerField = typeof(PacManager).GetField("_tcpListener", BindingFlags.Instance | BindingFlags.NonPublic)!;
            var listener = (TcpListener?)listenerField.GetValue(pacManager);
            await listener.Should().NotBeNull();
            var endpoint = (IPEndPoint)listener!.LocalEndpoint;
            await endpoint.Address.Should().BeEqualTo(IPAddress.Loopback);
            await endpoint.Port.Should().BeEqualTo(pacPort);

            using var stalledClient = new TcpClient();
            await stalledClient.ConnectAsync(IPAddress.Loopback, pacPort);

            using var activeClient = new TcpClient();
            using var timeoutCts = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            await activeClient.ConnectAsync(IPAddress.Loopback, pacPort, timeoutCts.Token);
            await using var stream = activeClient.GetStream();
            var requestBytes = Encoding.ASCII.GetBytes("GET /pac HTTP/1.0\r\nHost: 127.0.0.1\r\n\r\n");
            await stream.WriteAsync(requestBytes, timeoutCts.Token);
            await stream.FlushAsync(timeoutCts.Token);

            using var reader = new StreamReader(stream, Encoding.UTF8);
            var response = await reader.ReadToEndAsync(timeoutCts.Token);
            await response.Should().Contain("HTTP/1.0 200 OK");
            await response.Should().Contain($"PROXY 127.0.0.1:{httpPort};DIRECT;");
        }
        finally
        {
            pacManager.Stop();
            if (File.Exists(tempPacPath))
            {
                File.Delete(tempPacPath);
            }
        }
    }

    private static int GetUnusedLoopbackPort()
    {
        using var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        var port = ((IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();
        return port;
    }
}
