namespace ServiceLib.Helper;

/// <summary>
/// </summary>
public class HttpClientHelper
{
    private static readonly Lazy<HttpClientHelper> _instance = new(() => new());

    private readonly Lazy<SocketsHttpHandler> _directHandlerLazy = new(() => CreateSocketsHttpHandler(false));
    private readonly Lock _proxyLock = new();
    private int? _proxyPort;
    private SocketsHttpHandler? _proxyHandler;

    public static HttpClientHelper Instance => _instance.Value;

    public HttpMessageHandler DirectHandler => new SharedHandlerAdapter(_directHandlerLazy.Value);

    public HttpMessageHandler GetProxyHandler(int port)
    {
        lock (_proxyLock)
        {
            if (_proxyHandler is null || _proxyPort != port)
            {
                _proxyHandler = CreateProxySocketsHttpHandler(port);
                _proxyPort = port;
            }
            return new SharedHandlerAdapter(_proxyHandler);
        }
    }

    public HttpMessageHandler GetHandler(bool useProxy, int? proxyPort = null)
    {
        return useProxy ? GetProxyHandler(proxyPort ?? throw new ArgumentNullException(nameof(proxyPort))) : DirectHandler;
    }

    public HttpClient GetHttpClient()
    {
        return GetHttpClient(false);
    }

    public HttpClient GetHttpClient(bool useProxy, int? proxyPort = null)
    {
        var handler = GetHandler(useProxy, proxyPort);
        var client = new HttpClient(handler);
        return client;
    }

    public static SocketsHttpHandler CreateSocketsHttpHandler(bool useProxy, int? proxyPort = null)
    {
        SocketsHttpHandler handler;
        if (!useProxy)
        {
            handler = new()
            {
                UseProxy = false,
                UseCookies = false,
                ConnectTimeout = Global.DirectDownloadConnect,
            };
            handler.SslOptions.RemoteCertificateValidationCallback = CertPemManager.Instance.ValidateRemoteCertificate;
        }
        else
        {
            handler = CreateProxySocketsHttpHandler(proxyPort ?? throw new ArgumentNullException(nameof(proxyPort)));
        }
        return handler;
    }

    public static SocketsHttpHandler CreateSocketsHttpHandler(bool useProxy, CookieContainer cookieContainer, int? proxyPort = null)
    {
        var handler = CreateSocketsHttpHandler(useProxy, proxyPort);
        handler.UseCookies = true;
        handler.CookieContainer = cookieContainer;
        return handler;
    }

    public static SocketsHttpHandler CreateProxySocketsHttpHandler(IWebProxy proxy)
    {
        var handler = new SocketsHttpHandler
        {
            UseCookies = false,
            Proxy = proxy,
            ConnectTimeout = Global.ProxyDownloadConnect,
        };
        handler.SslOptions.RemoteCertificateValidationCallback = CertPemManager.Instance.ValidateRemoteCertificate;
        return handler;
    }

    public static SocketsHttpHandler CreateProxySocketsHttpHandler(int port)
    {
        return CreateProxySocketsHttpHandler(new WebProxy($"socks5://{Global.Loopback}:{port}"));
    }

    public static SocketsHttpHandler CreateProxySocketsHttpHandler(IWebProxy proxy, CookieContainer cookieContainer)
    {
        var handler = CreateProxySocketsHttpHandler(proxy);
        handler.UseCookies = true;
        handler.CookieContainer = cookieContainer;
        return handler;
    }

    public static SocketsHttpHandler CreateProxySocketsHttpHandler(int port, CookieContainer cookieContainer)
    {
        var handler = CreateProxySocketsHttpHandler(port);
        handler.UseCookies = true;
        handler.CookieContainer = cookieContainer;
        return handler;
    }

    public HttpMessageHandler CreateFallbackHandler(bool preferProxy, int proxyPort)
    {
        var primaryHandler = preferProxy ? GetProxyHandler(proxyPort) : DirectHandler;
        var fallbackHandler = preferProxy ? DirectHandler : GetProxyHandler(proxyPort);
        return new DualHandlerFallbackHandler(primaryHandler, fallbackHandler);
    }

    public HttpMessageHandler CreateFallbackHandler(bool preferProxy, CookieContainer cookieContainer, int proxyPort)
    {
        var primaryHandler = preferProxy ? CreateSocketsHttpHandler(true, cookieContainer, proxyPort) : CreateSocketsHttpHandler(false, cookieContainer);
        var fallbackHandler = preferProxy ? CreateSocketsHttpHandler(false, cookieContainer) : CreateSocketsHttpHandler(true, cookieContainer, proxyPort);
        return new DualHandlerFallbackHandler(primaryHandler, fallbackHandler);
    }

    private class DualHandlerFallbackHandler(
        HttpMessageHandler primaryHandler,
        HttpMessageHandler fallbackHandler)
        : DelegatingHandler(primaryHandler)
    {
        private readonly HttpMessageInvoker _fallbackInvoker = new(fallbackHandler);

        private bool _disposed;

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var contentBytes = await BufferContentAsync(request, cancellationToken);

            try
            {
                var response = await base.SendAsync(request, cancellationToken);

                if (IsRetriableStatusCode(response.StatusCode))
                {
                    response.Dispose();
                    ResetRequestContent(request, contentBytes);
                    return await _fallbackInvoker.SendAsync(request, cancellationToken);
                }

                return response;
            }
            catch (Exception ex) when (IsNetworkOrTimeoutException(ex) && !cancellationToken.IsCancellationRequested)
            {
                ResetRequestContent(request, contentBytes);
                return await _fallbackInvoker.SendAsync(request, cancellationToken);
            }
        }

        private static async Task<byte[]?> BufferContentAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.Content == null)
            {
                return null;
            }
            return await request.Content.ReadAsByteArrayAsync(cancellationToken);
        }

        private static void ResetRequestContent(HttpRequestMessage request, byte[]? contentBytes)
        {
            if (contentBytes == null)
            {
                return;
            }

            var newContent = new ByteArrayContent(contentBytes);

            if (request.Content != null)
            {
                foreach (var header in request.Content.Headers)
                {
                    newContent.Headers.TryAddWithoutValidation(header.Key, header.Value);
                }
            }

            request.Content = newContent;
        }

        private static bool IsNetworkOrTimeoutException(Exception ex)
        {
            return ex is HttpRequestException or TaskCanceledException;
        }

        private static bool IsRetriableStatusCode(HttpStatusCode statusCode) =>
            statusCode is HttpStatusCode.BadGateway          // 502
                or HttpStatusCode.ServiceUnavailable   // 503
                or HttpStatusCode.GatewayTimeout;      // 504

        protected override void Dispose(bool disposing)
        {
            if (!disposing || _disposed)
            {
                return;
            }
            _disposed = true;
            // DelegatingHandler skips disposing InnerHandler once a request has been sent,
            // so the primary handler would never be released. base.Dispose is not called on
            // purpose: it would release InnerHandler a second time when no request has started.
            _fallbackInvoker.Dispose();
            InnerHandler?.Dispose();
        }
    }

    public class SharedHandlerAdapter(HttpMessageHandler sharedHandler) : HttpMessageHandler
    {
        private readonly HttpMessageInvoker _invoker = new(
            sharedHandler,
            disposeHandler: false);

        protected override HttpResponseMessage Send(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            return _invoker.Send(request, cancellationToken);
        }

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            return _invoker.SendAsync(request, cancellationToken);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _invoker.Dispose();
            }

            base.Dispose(disposing);
        }
    }
}
