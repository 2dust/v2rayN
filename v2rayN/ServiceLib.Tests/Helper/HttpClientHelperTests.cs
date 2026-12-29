using System.Net;
using System.Net.Sockets;

namespace ServiceLib.Tests.Helper;

public class HttpClientHelperTests
{
    [Test]
    public async Task CreateSocketsHttpHandler_UsesSuppliedProxyPort()
    {
        var cookies = new CookieContainer();
        using var handler = HttpClientHelper.CreateSocketsHttpHandler(true, cookies, 12345);

        var address = handler.Proxy!.GetProxy(new Uri("http://example.test/"));
        await address.Scheme.Should().BeEqualTo("socks5");
        await address.Port.Should().BeEqualTo(12345);
        await ReferenceEquals(handler.CookieContainer, cookies).Should().BeTrue();
    }

    [Test]
    public async Task GetHttpClient_UsesUpdatedProxyPort()
    {
        using var first = new TcpListener(IPAddress.Loopback, 0);
        using var second = new TcpListener(IPAddress.Loopback, 0);
        first.Start();
        second.Start();
        var helper = new HttpClientHelper();

        foreach (var listener in new[] { first, second })
        {
            var port = ((IPEndPoint)listener.LocalEndpoint).Port;
            using var client = helper.GetHttpClient(true, port);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            var request = client.GetAsync("http://example.test/", timeout.Token);
            using var connection = await listener.AcceptTcpClientAsync(timeout.Token);
            var greeting = new byte[3];
            await connection.GetStream().ReadExactlyAsync(greeting, timeout.Token);
            await greeting[0].Should().BeEqualTo((byte)5);
            connection.Close();
            try
            {
                await request;
                throw new InvalidOperationException("The closed proxy unexpectedly completed the request.");
            }
            catch (HttpRequestException)
            {
            }
        }
    }

    [Test]
    public async Task CreateSocketsHttpHandler_ProxyWithoutPortThrows()
    {
        var threw = false;
        try
        {
            using var handler = HttpClientHelper.CreateSocketsHttpHandler(true);
        }
        catch (ArgumentNullException ex) when (ex.ParamName == "proxyPort")
        {
            threw = true;
        }

        await threw.Should().BeTrue();
    }
}
