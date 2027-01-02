namespace ServiceLib.Tests.Services;

public class DownloadServiceHeadersTests
{
    [Test]
    [Arguments(false, false)]
    [Arguments(false, true)]
    [Arguments(true, false)]
    [Arguments(true, true)]
    public async Task TryDownloadString_ShouldSendCustomHeadersThroughBothDownloaders(bool useProxy, bool failFirstRequest)
    {
        await CertPemManager.Instance.Init(new Config { GuiItem = new GUIItem() });
        await using var server = new SubscriptionHttpServer(failFirstRequest);
        const string json = """
            {
              "accept": "application/json",
              "user-agent": "CustomSubscriptionClient/1.0",
              "authorization": "Bearer test-token",
              "X-hwid": "test-device",
              "Cookie": "session=test",
              "Content-Type": "application/json"
            }
            """;
        await HttpRequestHeadersHelper.TryParse(json, out var headers).Should().BeTrue();
        IWebProxy? proxy = useProxy ? new WebProxy(server.Url) : null;
        var handler = proxy is null ? HttpClientHelper.Instance.DirectHandler : HttpClientHelper.CreateProxySocketsHttpHandler(proxy, new());
        var headersHandler = HttpRequestHeadersHelper.CreateHandler(handler, "CustomSubscriptionClient/1.0", "*/*", headers);
        using var service = new DownloadService
        {
            Handler = headersHandler,
            DisposeHandler = true,
        };
        var uri = new UriBuilder(useProxy ? "http://subscription.invalid/sub" : server.Url)
        {
            UserName = "user",
            Password = "password",
        }.Uri;

        var content = await service.TryDownloadString(uri.AbsoluteUri).WaitAsync(TimeSpan.FromSeconds(20));

        await content.Should().BeEqualTo(SubscriptionHttpServer.Body);
        await (server.Requests.Count >= (failFirstRequest ? 2 : 1)).Should().BeTrue();
        foreach (var request in server.Requests)
        {
            await request["Accept"].Should().BeEqualTo("application/json");
            await request["User-Agent"].Should().BeEqualTo("CustomSubscriptionClient/1.0");
            await request["Authorization"].Should().BeEqualTo("Bearer test-token");
            await request["X-hwid"].Should().BeEqualTo("test-device");
            await request["Cookie"].Should().BeEqualTo("session=test");
            await request["Content-Type"].Should().BeEqualTo("application/json");
        }
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task TryDownloadString_ShouldKeepDefaultAcceptUserAgentAndBasicAuth(bool failFirstRequest)
    {
        await CertPemManager.Instance.Init(new Config { GuiItem = new GUIItem() });
        await using var server = new SubscriptionHttpServer(failFirstRequest);
        using var handler = HttpRequestHeadersHelper.CreateHandler(HttpClientHelper.CreateSocketsHttpHandler(false, new()), "ExistingClient/1.0", "*/*", null);
        var service = new DownloadService { Handler = handler };
        var helper = new DownloaderHelper { Handler = handler };
        var uri = new UriBuilder(server.Url) { UserName = "user", Password = "password" }.Uri;

        await (await service.TryDownloadString(uri.AbsoluteUri).WaitAsync(TimeSpan.FromSeconds(20))).Should().BeEqualTo(SubscriptionHttpServer.Body);
        await (await helper.DownloadStringAsync(uri.AbsoluteUri).WaitAsync(TimeSpan.FromSeconds(20))).Should().BeEqualTo(SubscriptionHttpServer.Body);
        foreach (var request in server.Requests)
        {
            await request["Accept"].Should().BeEqualTo("*/*");
            await request["User-Agent"].Should().BeEqualTo("ExistingClient/1.0");
            await request["Authorization"].Should().BeEqualTo("Basic dXNlcjpwYXNzd29yZA==");
            await request.ContainsKey("X-hwid").Should().BeFalse();
        }
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task DownloadDataAsync_ShouldUseOneRequestPerAttemptAndLeaveHandlerOpen(bool failFirstRequest)
    {
        await using var server = new SubscriptionHttpServer(failFirstRequest);
        using var handler = new TrackingHandler(new SocketsHttpHandler { UseProxy = false });
        using var service = new DownloadService { Handler = handler };
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var progress = new List<string>();

        await service.DownloadDataAsync(server.Url, (_, speed) =>
        {
            progress.Add(speed);
            return Task.CompletedTask;
        }, timeout.Token);

        await server.Requests.Count.Should().BeEqualTo(failFirstRequest ? 2 : 1);
        await decimal.TryParse(progress.Last(), out _).Should().BeTrue();
        await handler.DisposeCount.Should().BeEqualTo(0);
    }

    [Test]
    public async Task TryDownloadString_ShouldNotShareHeadersWithOtherDownloads()
    {
        await CertPemManager.Instance.Init(new Config { GuiItem = new GUIItem() });
        await using var server = new SubscriptionHttpServer();
        var handler = HttpRequestHeadersHelper.CreateHandler(HttpClientHelper.CreateSocketsHttpHandler(false, new()), "TestClient/1.0", "*/*", new Dictionary<string, string> { ["X-hwid"] = "first-device" });
        using var subscription = new DownloadService
        {
            Handler = handler,
            DisposeHandler = true,
        };
        var ordinaryDownload = new DownloadService();

        await (await subscription.TryDownloadString(server.Url)).Should().BeEqualTo(SubscriptionHttpServer.Body);
        await (await ordinaryDownload.TryDownloadString(server.Url)).Should().BeEqualTo(SubscriptionHttpServer.Body);

        var requests = server.Requests.ToArray();
        await requests.Length.Should().BeEqualTo(2);
        await requests[0]["X-hwid"].Should().BeEqualTo("first-device");
        await requests[1].ContainsKey("X-hwid").Should().BeFalse();
        await requests[1].ContainsKey("Accept").Should().BeFalse();
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task FallbackHandler_UsesSuppliedProxyAndFallsBackToDirect(bool useCookies)
    {
        await using var server = new SubscriptionHttpServer();
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var rejectProxy = Task.Run(async () =>
        {
            using var connection = await listener.AcceptTcpClientAsync(timeout.Token);
            var greeting = new byte[3];
            await connection.GetStream().ReadExactlyAsync(greeting, timeout.Token);
            return greeting[0];
        });
        var helper = new HttpClientHelper();
        using var handler = useCookies
            ? helper.CreateFallbackHandler(true, new CookieContainer(), port)
            : helper.CreateFallbackHandler(true, port);
        using var client = new HttpClient(handler);

        var content = await client.GetStringAsync(server.Url, timeout.Token);

        await (await rejectProxy).Should().BeEqualTo((byte)5);
        await content.Should().BeEqualTo(SubscriptionHttpServer.Body);
        await server.Requests.Count.Should().BeEqualTo(1);
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task FallbackHandler_PrefersDirectConnection(bool useCookies)
    {
        await using var server = new SubscriptionHttpServer();
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var helper = new HttpClientHelper();
        using var handler = useCookies
            ? helper.CreateFallbackHandler(false, new CookieContainer(), port)
            : helper.CreateFallbackHandler(false, port);
        using var client = new HttpClient(handler);

        var content = await client.GetStringAsync(server.Url).WaitAsync(TimeSpan.FromSeconds(10));

        await content.Should().BeEqualTo(SubscriptionHttpServer.Body);
        await server.Requests.Count.Should().BeEqualTo(1);
        await listener.Pending().Should().BeFalse();
    }

    [Test]
    public async Task GetHttpClient_WithoutArgumentsUsesDirectConnection()
    {
        await using var server = new SubscriptionHttpServer();
        var helper = new HttpClientHelper();
        using var client = helper.GetHttpClient();

        var content = await client.GetStringAsync(server.Url).WaitAsync(TimeSpan.FromSeconds(10));

        await content.Should().BeEqualTo(SubscriptionHttpServer.Body);
        await server.Requests.Count.Should().BeEqualTo(1);
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task FallbackHandler_DirectFailureUsesSuppliedProxy(bool useCookies)
    {
        await using var server = new SubscriptionHttpServer(failFirstRequest: true);
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var proxyRequest = Task.Run(async () =>
        {
            using var connection = await listener.AcceptTcpClientAsync(timeout.Token);
            await using var stream = connection.GetStream();
            var greeting = new byte[2];
            await stream.ReadExactlyAsync(greeting, timeout.Token);
            var methods = new byte[greeting[1]];
            await stream.ReadExactlyAsync(methods, timeout.Token);
            await stream.WriteAsync(new byte[] { 5, 0 }, timeout.Token);

            var header = new byte[4];
            await stream.ReadExactlyAsync(header, timeout.Token);
            var addressLength = header[3] switch
            {
                1 => 4,
                4 => 16,
                3 => stream.ReadByte(),
                _ => throw new InvalidOperationException("Unexpected SOCKS address type."),
            };
            var addressAndPort = new byte[addressLength + 2];
            await stream.ReadExactlyAsync(addressAndPort, timeout.Token);
            await stream.WriteAsync(new byte[] { 5, 0, 0, 1, 127, 0, 0, 1, 0, 0 }, timeout.Token);

            using var reader = new StreamReader(stream, Encoding.ASCII, leaveOpen: true);
            var requestLine = await reader.ReadLineAsync(timeout.Token);
            while (await reader.ReadLineAsync(timeout.Token) is { Length: > 0 }) { }
            const string body = "proxy-response";
            var response = $"HTTP/1.1 200 OK\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n{body}";
            await stream.WriteAsync(Encoding.ASCII.GetBytes(response), timeout.Token);
            var destinationPort = (addressAndPort[^2] << 8) | addressAndPort[^1];
            return (greeting[0], header[1], destinationPort, requestLine);
        });
        var helper = new HttpClientHelper();
        using var handler = useCookies
            ? helper.CreateFallbackHandler(false, new CookieContainer(), port)
            : helper.CreateFallbackHandler(false, port);
        using var client = new HttpClient(handler);

        var content = await client.GetStringAsync(server.Url, timeout.Token);
        var (version, command, destinationPort, requestLine) = await proxyRequest;

        await server.Requests.Count.Should().BeEqualTo(1);
        await version.Should().BeEqualTo((byte)5);
        await command.Should().BeEqualTo((byte)1);
        await destinationPort.Should().BeEqualTo(new Uri(server.Url).Port);
        await requestLine.Should().BeEqualTo("GET /subscription HTTP/1.1");
        await content.Should().BeEqualTo("proxy-response");
    }

    [Test]
    public async Task DownloadService_ShouldSendRandomUserAgent()
    {
        await CertPemManager.Instance.Init(new Config { GuiItem = new GUIItem() });
        await using var server = new SubscriptionHttpServer();
        using var service = new DownloadService();

        await Regex.IsMatch(service.UserAgent, "^[A-Za-z][a-z]{3,9}/\\d{1,2}\\.\\d{1,2}\\.\\d{1,2}$").Should().BeTrue();
        await service.UserAgent.Contains("Downloader", StringComparison.OrdinalIgnoreCase).Should().BeFalse();

        await (await service.TryDownloadString(server.Url).WaitAsync(TimeSpan.FromSeconds(20)))
            .Should().BeEqualTo(SubscriptionHttpServer.Body);
        await (server.Requests.Count >= 1).Should().BeTrue();
        foreach (var request in server.Requests)
        {
            await request["User-Agent"].Should().BeEqualTo(service.UserAgent);
        }
    }

    [Test]
    public async Task DownloadService_ShouldSendSameUserAgentThroughDownloader()
    {
        await CertPemManager.Instance.Init(new Config { GuiItem = new GUIItem() });
        await using var server = new SubscriptionHttpServer();
        using var service = new DownloadService();

        var content = await service.DownloaderHelper.DownloadStringAsync(server.Url).WaitAsync(TimeSpan.FromSeconds(20));

        await content.Should().BeEqualTo(SubscriptionHttpServer.Body);
        await (server.Requests.Count >= 1).Should().BeTrue();
        foreach (var request in server.Requests)
        {
            await request["User-Agent"].Should().BeEqualTo(service.UserAgent);
        }
    }

    [Test]
    public async Task Dispose_ShouldReleaseHandlerAfterDownload()
    {
        await CertPemManager.Instance.Init(new Config { GuiItem = new GUIItem() });
        await using var server = new SubscriptionHttpServer();
        var inner = new TrackingHandler(HttpClientHelper.CreateSocketsHttpHandler(false, new()));
        var service = new DownloadService { Handler = inner, DisposeHandler = true };

        await (await service.TryDownloadString(server.Url)).Should().BeEqualTo(SubscriptionHttpServer.Body);
        await (inner.DisposeCount == 0).Should().BeTrue();

        service.Dispose();
        await (inner.DisposeCount == 1).Should().BeTrue();
    }

    [Test]
    public async Task SubscriptionHeadersHandler_ShouldReleaseInnerHandlerAfterDownload()
    {
        await CertPemManager.Instance.Init(new Config { GuiItem = new GUIItem() });
        await using var server = new SubscriptionHttpServer();
        var inner = new TrackingHandler(HttpClientHelper.CreateSocketsHttpHandler(false, new()));
        var handler = HttpRequestHeadersHelper.CreateHandler(inner, "TestClient/1.0", "*/*", null);
        var service = new DownloadService { Handler = handler, DisposeHandler = true };

        await (await service.TryDownloadString(server.Url)).Should().BeEqualTo(SubscriptionHttpServer.Body);

        service.Dispose();
        await inner.DisposeCount.Should().BeEqualTo(1);
    }

    private sealed class TrackingHandler : HttpMessageHandler
    {
        private readonly HttpMessageInvoker _innerInvoker;
        private int _disposeCount;

        public TrackingHandler(HttpMessageHandler innerHandler)
        {
            _innerInvoker = new HttpMessageInvoker(innerHandler);
        }

        public int DisposeCount => _disposeCount;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            return _innerInvoker.SendAsync(request, cancellationToken);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                Interlocked.Increment(ref _disposeCount);
                _innerInvoker.Dispose();
            }
            base.Dispose(disposing);
        }
    }

    private sealed class SubscriptionHttpServer : IAsyncDisposable
    {
        public const string Body = "subscription-test-content";
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private readonly CancellationTokenSource _cancellation = new();
        private readonly Task _serverTask;
        private readonly bool _failFirstRequest;

        public string Url { get; }
        public ConcurrentQueue<Dictionary<string, string>> Requests { get; } = new();

        public SubscriptionHttpServer(bool failFirstRequest = false)
        {
            _failFirstRequest = failFirstRequest;
            _listener.Start();
            Url = $"http://127.0.0.1:{((IPEndPoint)_listener.LocalEndpoint).Port}/subscription";
            _serverTask = ServeAsync();
        }

        private async Task ServeAsync()
        {
            var cancellationToken = _cancellation.Token;
            while (!cancellationToken.IsCancellationRequested)
            {
                using var client = await _listener.AcceptTcpClientAsync(cancellationToken);
                await using var stream = client.GetStream();
                using var reader = new StreamReader(stream, Encoding.ASCII, leaveOpen: true);
                var requestLine = await reader.ReadLineAsync(cancellationToken);
                if (requestLine == null)
                {
                    continue;
                }

                var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                while (await reader.ReadLineAsync(cancellationToken) is { Length: > 0 } line)
                {
                    var separator = line.IndexOf(':');
                    var name = line.Substring(0, separator);
                    var value = line.Substring(separator + 1).Trim();
                    headers[name] = headers.TryGetValue(name, out var previous) ? $"{previous}, {value}" : value;
                }
                Requests.Enqueue(headers);

                var status = _failFirstRequest && Requests.Count == 1 ? "503 Service Unavailable" : "200 OK";
                var body = requestLine.StartsWith("HEAD ") ? "" : Body;
                var response = $"HTTP/1.1 {status}\r\nContent-Length: {Body.Length}\r\nConnection: close\r\n\r\n{body}";
                await stream.WriteAsync(Encoding.ASCII.GetBytes(response), cancellationToken);
            }
        }

        public async ValueTask DisposeAsync()
        {
            await _cancellation.CancelAsync();
            _listener.Stop();
            try
            {
                await _serverTask;
            }
            catch (OperationCanceledException)
            {
            }
            finally
            {
                _cancellation.Dispose();
            }
        }
    }
}
