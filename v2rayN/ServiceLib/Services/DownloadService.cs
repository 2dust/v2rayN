namespace ServiceLib.Services;

/// <summary>
///     Download
/// </summary>
public class DownloadService : IDisposable
{
    private static readonly string _tag = "DownloadService";

    private HttpMessageHandler _handler;

    public DownloadService()
    {
        UserAgent = BuildRandomUserAgent();
        _handler = new UserAgentHandler(HttpClientHelper.Instance.DirectHandler, UserAgent);
    }

    /// <summary>
    ///     User-Agent sent by every request of this instance.
    /// </summary>
    public string UserAgent { get; }

    public HttpMessageHandler Handler
    {
        get => _handler;
        init => _handler = new UserAgentHandler(value, UserAgent);
    }

    public bool DisposeHandler { get; init; } = false;

    public DownloaderHelper DownloaderHelper
    {
        get
        {
            field ??= new DownloaderHelper
            {
                Handler = Handler,
                DisposeHandler = false,
            };
            return field;
        }
    }

    public event EventHandler<UpdateResult>? UpdateCompleted;

    public event ErrorEventHandler? Error;

    public static async Task<DownloadService> CreateDownloadServiceWithCheck(bool preferProxy = true)
    {
        var webProxy = await CheckProxy(preferProxy);
        var cookieContainer = new CookieContainer();
        if (webProxy is not null)
        {
            return new DownloadService
            {
                Handler = HttpClientHelper.CreateProxySocketsHttpHandler(webProxy, cookieContainer),
                DisposeHandler = true,
            };
        }
        return new DownloadService
        {
            Handler = HttpClientHelper.CreateSocketsHttpHandler(false, cookieContainer),
            DisposeHandler = true,
        };
    }

    public static DownloadService CreateDownloadServiceWithFallback(bool preferProxy = true)
    {
        return new DownloadService
        {
            Handler = HttpClientHelper.Instance.CreateFallbackHandler(preferProxy, new(), ConfigTextHandler.GetLocalPort()),
            DisposeHandler = true,
        };
    }

    /// <summary>
    ///     Downloads data with the specified proxy and reports progress messages.
    /// </summary>
    public async Task<int> DownloadDataAsync(string url, Func<bool, string, Task> updateFunc,
        CancellationToken cancellationToken = default)
    {
        try
        {
            await DownloadDataAsync4Speed(url, OnProgress, cancellationToken);

            void OnProgress(string message)
            {
                cancellationToken.ThrowIfCancellationRequested();
                updateFunc.Invoke(false, $"{message}");
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            await updateFunc.Invoke(false, ex.Message);
            if (ex.InnerException != null)
            {
                await updateFunc.Invoke(false, ex.InnerException.Message);
            }
        }
        return 0;
    }

    private async Task DownloadDataAsync4Speed(string url, Action<string> onProgress,
        CancellationToken cancellationToken = default)
    {
        if (url.IsNullOrEmpty())
        {
            throw new ArgumentNullException(nameof(url));
        }

        using var client = new HttpClient(GetHandler(), disposeHandler: false);
        var buffer = new byte[64 * 1024];
        double maxSpeed = 0;

        for (var attempt = 0; ; attempt++)
        {
            try
            {
                // Measure throughput without keeping the response body in memory.
                var timer = Stopwatch.StartNew();
                await using var stream = await client.GetStreamAsync(url, cancellationToken);
                long bytes = 0;
                int count;
                while ((count = await stream.ReadAsync(buffer, cancellationToken)) > 0)
                {
                    bytes += count;
                    var elapsed = timer.Elapsed;
                    if (elapsed.TotalSeconds >= 1)
                    {
                        maxSpeed = Math.Max(maxSpeed, bytes / elapsed.TotalSeconds);
                        onProgress((maxSpeed / 1_000_000).ToString("#0.0"));
                        bytes = 0;
                        timer.Restart();
                    }
                }

                // A short download may finish before the first progress update.
                var duration = timer.Elapsed;
                if (maxSpeed == 0 && bytes > 0 && duration > TimeSpan.Zero)
                {
                    maxSpeed = bytes / duration.TotalSeconds;
                }
                break;
            }
            catch (Exception ex) when (attempt < 2
                && !cancellationToken.IsCancellationRequested
                && ex is IOException or HttpRequestException
                {
                    StatusCode: null or HttpStatusCode.RequestTimeout or >= HttpStatusCode.InternalServerError
                })
            {
                // Retry transient transport failures within the caller's speed test timeout.
            }
        }

        onProgress(maxSpeed > 0 ? (maxSpeed / 1_000_000).ToString("#0.0") : "0");
    }

    /// <summary>
    ///     Downloads a file and reports progress through events.
    /// </summary>
    public async Task DownloadFileAsync(FileDownloadRequest request, CancellationToken cancellationToken = default)
    {
        try
        {
            UpdateCompleted?.Invoke(this, new UpdateResult(false, $"{ResUI.Downloading}   {request.FileUrl}"));

            Exception? downloadError = null;

            await DownloaderHelper.DownloadFileAsync(
                request,
                OnProgress,
                cancellationToken);

            if (downloadError != null)
            {
                Logging.SaveLog(_tag, downloadError);
                Error?.Invoke(this, new ErrorEventArgs(downloadError));
            }

            void OnProgress(FileDownloadState state)
            {
                if (cancellationToken.IsCancellationRequested)
                {
                    return;
                }
                if (state.Error != null)
                {
                    downloadError = state.Error;
                    return;
                }

                var speedText = $"{Utils.HumanFy((long)state.SpeedBytesPerSecond / 1024)}/s";
                var progressText = $"{Utils.HumanFy(state.DownloadedBytes / 1024)}/{Utils.HumanFy(state.TotalBytes / 1024)}";

                UpdateCompleted?.Invoke(this,
                    new UpdateResult(state.Completed, $"{speedText} | {progressText}"));
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            Logging.SaveLog(_tag, ex);
            Error?.Invoke(this, new ErrorEventArgs(ex));
        }
    }

    public async Task DownloadSmallFilesAsync(List<FileDownloadRequest> requests,
        CancellationToken cancellationToken = default)
    {
        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        Exception? firstError = null;

        try
        {
            UpdateCompleted?.Invoke(this, new UpdateResult(false, $"{ResUI.Downloading} 0/{requests.Count}"));

            await DownloaderHelper.DownloadSmallFilesAsync(
                requests,
                OnProgress,
                linkedCts.Token);

            if (firstError != null)
            {
                Logging.SaveLog(_tag, firstError);
                Error?.Invoke(this, new ErrorEventArgs(firstError));
            }

            void OnProgress(ReadOnlyMemory<FileDownloadState> states)
            {
                if (cancellationToken.IsCancellationRequested || linkedCts.IsCancellationRequested)
                {
                    return;
                }
                var span = states.Span;
                var successCount = 0;
                double totalSpeed = 0;
                long totalDownloadedBytes = 0;
                long totalTotalBytes = 0;
                List<string>? downloadingNames = null;

                foreach (ref readonly var item in span)
                {
                    if (item.Error != null)
                    {
                        if (Interlocked.CompareExchange(ref firstError, item.Error, null) == null)
                        {
                            linkedCts.Cancel();
                        }
                        continue;
                    }

                    if (item.Completed)
                    {
                        successCount++;
                    }
                    else if (item.TotalBytes > 0)
                    {
                        totalSpeed += item.SpeedBytesPerSecond;
                        totalDownloadedBytes += item.DownloadedBytes;
                        totalTotalBytes += item.TotalBytes;
                        downloadingNames ??= new List<string>(span.Length);
                        downloadingNames.Add(item.Request.FileName);
                    }
                }

                var allSuccess = successCount == span.Length;
                var downloadingFileName = downloadingNames != null ? string.Join(", ", downloadingNames) : string.Empty;

                UpdateCompleted?.Invoke(this,
                    new UpdateResult(allSuccess,
                        $"{successCount}/{span.Length} | {Utils.HumanFy((long)totalSpeed / 1024)}/s {Utils.HumanFy(totalDownloadedBytes / 1024)}/{Utils.HumanFy(totalTotalBytes / 1024)} {downloadingFileName}"));
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException) when (linkedCts.IsCancellationRequested && firstError != null)
        {
            Logging.SaveLog(_tag, firstError);
            Error?.Invoke(this, new ErrorEventArgs(firstError));
        }
        catch (Exception ex)
        {
            Logging.SaveLog(_tag, ex);
            Error?.Invoke(this, new ErrorEventArgs(ex));
        }
    }

    /// <summary>
    ///     Gets redirect target URL without following redirects automatically.
    /// </summary>
    public async Task<string?> GetFinalUrlAsync(string url, CancellationToken cancellationToken = default)
    {
        using var client = new HttpClient(GetHandler(), false);
        using var response = await client.GetAsync(url, cancellationToken);

        var originalUri = new Uri(url);
        var finalUri = response.RequestMessage?.RequestUri;
        if (finalUri is not null && !Uri.Equals(originalUri, finalUri))
        {
            return finalUri.ToString();
        }

        Error?.Invoke(this, new ErrorEventArgs(new Exception("StatusCode error: " + response.StatusCode)));
        Logging.SaveLog("StatusCode error: " + url);
        return null;
    }

    /// <summary>
    ///     Tries to download string content with a specified proxy.
    /// </summary>
    public async Task<string?> TryDownloadString(string url,
        CancellationToken cancellationToken = default)
    {
        try
        {
            var result1 = await DownloadStringAsync(url, cancellationToken);
            if (result1.IsNotEmpty())
            {
                return result1;
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            Logging.SaveLog(_tag, ex);
            Error?.Invoke(this, new ErrorEventArgs(ex));
            if (ex.InnerException != null)
            {
                Error?.Invoke(this, new ErrorEventArgs(ex.InnerException));
            }
        }

        try
        {
            var result2 = await DownloadStringViaDownloader(url, cancellationToken);
            if (result2.IsNotEmpty())
            {
                return result2;
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            Logging.SaveLog(_tag, ex);
            Error?.Invoke(this, new ErrorEventArgs(ex));
            if (ex.InnerException != null)
            {
                Error?.Invoke(this, new ErrorEventArgs(ex.InnerException));
            }
        }

        return null;
    }

    /// <summary>
    ///     Downloads string content via HttpClient.
    /// </summary>
    private async Task<string?> DownloadStringAsync(string url,
        CancellationToken cancellationToken = default)
    {
        try
        {
            using var client = new HttpClient(GetHandler(), false);
            client.Timeout = Timeout.InfiniteTimeSpan;

            var uri = new Uri(url);
            if (uri.UserInfo.IsNotEmpty())
            {
                client.DefaultRequestHeaders.Authorization =
                    new System.Net.Http.Headers.AuthenticationHeaderValue("Basic", Utils.Base64Encode(uri.UserInfo));
            }

            using var timeoutCts = new CancellationTokenSource();
            timeoutCts.CancelAfter(Global.ProxyFetch);
            using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeoutCts.Token);

            return await client.GetStringAsync(url, linkedCts.Token);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            Logging.SaveLog(_tag, ex);
            Error?.Invoke(this, new ErrorEventArgs(ex));
            if (ex.InnerException != null)
            {
                Error?.Invoke(this, new ErrorEventArgs(ex.InnerException));
            }
        }

        return null;
    }

    /// <summary>
    ///     Downloads string content via DownloaderHelper.
    /// </summary>
    private async Task<string?> DownloadStringViaDownloader(string url,
        CancellationToken cancellationToken = default)
    {
        try
        {
            var result =
                await DownloaderHelper.DownloadStringAsync(url,
                    cancellationToken);
            return result;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            Logging.SaveLog(_tag, ex);
            Error?.Invoke(this, new ErrorEventArgs(ex));
            if (ex.InnerException != null)
            {
                Error?.Invoke(this, new ErrorEventArgs(ex.InnerException));
            }
        }
        return null;
    }

    /// <summary>
    ///     Creates local SOCKS proxy when proxy switch is enabled.
    /// </summary>
    public static async Task<WebProxy?> CheckProxy(bool blProxy, CancellationToken cancellationToken = default)
    {
        if (!blProxy)
        {
            return null;
        }
        var port = ConfigTextHandler.GetLocalPort();
        if (!await SocksPortCheck(Global.Loopback, port, cancellationToken))
        {
            return null;
        }

        return new WebProxy($"socks5://{Global.Loopback}:{port}");
    }

    /// <summary>
    ///     Checks whether the specified TCP endpoint is reachable.
    /// </summary>
    private static async Task<bool> SocksPortCheck(string ip, int port, CancellationToken cancellationToken = default)
    {
        using var rootTimeOutCts = new CancellationTokenSource(Global.LocalFetch);
        using var rootCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, rootTimeOutCts.Token);
        var rootToken = rootCts.Token;

        // SOCKS5 client greeting: VER=5, NMETHODS=1, METHOD=0x00 (no auth)
        ReadOnlyMemory<byte> greeting = new byte[] { 0x05, 0x01, 0x00 };
        var buf = new byte[2];

        while (!rootToken.IsCancellationRequested)
        {
            using var tcp = new TcpClient();
            using var attemptCts = new CancellationTokenSource(TimeSpan.FromMilliseconds(50));
            using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(rootToken, attemptCts.Token);
            var linkedToken = linkedCts.Token;
            try
            {
                await tcp.ConnectAsync(ip, port, linkedToken);
                var stream = tcp.GetStream();

                await stream.WriteAsync(greeting, linkedToken);

                var read = await stream.ReadAsync(buf.AsMemory(0, 2), linkedToken);

                // Server selection: VER=5, METHOD=0x00 — proxy is fully ready
                if (read == 2 && buf[0] == 0x05)
                {
                    return true;
                }
            }
            catch (OperationCanceledException)
            {
                if (!rootToken.IsCancellationRequested)
                {
                    continue;
                }
                Logging.SaveLog($"SocksPortCheck Timeout waiting for proxy port {port} to be ready.");
                return false;
            }
            catch (SocketException ex) when (ex.SocketErrorCode == SocketError.ConnectionRefused)
            {
                // Connection refused, proxy not ready yet, wait 50ms before retrying
                try
                {
                    await Task.Delay(50, rootToken);
                }
                catch (OperationCanceledException)
                {
                    Logging.SaveLog($"SocksPortCheck Timeout waiting for proxy port {port} to be ready.");
                    return false;
                }
            }
            catch
            {
                // Ignore other exceptions and continue
            }
        }
        return false;
    }

    private HttpMessageHandler GetHandler()
    {
        return Handler;
    }

    private const string UaConsonants = "bcdfghjklmnpqrstvwxz";
    private const string UaVowels = "aeiou";

    private static string BuildRandomUserAgent()
    {
        var syllables = Random.Shared.Next(2, 4);
        var name = new StringBuilder(16);
        for (var i = 0; i < syllables; i++)
        {
            name.Append(UaConsonants[Random.Shared.Next(UaConsonants.Length)]);
            name.Append(UaVowels[Random.Shared.Next(UaVowels.Length)]);
            if (Random.Shared.Next(3) == 0)
            {
                name.Append(UaConsonants[Random.Shared.Next(UaConsonants.Length)]);
            }
        }
        name[0] = char.ToUpperInvariant(name[0]);
        return $"{name}/{Random.Shared.Next(1, 10)}.{Random.Shared.Next(0, 20)}.{Random.Shared.Next(0, 100)}";
    }

    /// <summary>
    ///     Replaces the User-Agent of the outgoing request, independently of whatever the inner
    ///     client or downloader set (e.g. Downloader puts its own UA into DefaultRequestHeaders).
    /// </summary>
    private sealed class UserAgentHandler : HttpMessageHandler
    {
        private readonly HttpMessageInvoker _innerInvoker;
        private readonly string _userAgent;

        public UserAgentHandler(HttpMessageHandler innerHandler, string userAgent)
        {
            _innerInvoker = new HttpMessageInvoker(innerHandler, disposeHandler: true);
            _userAgent = userAgent;
        }

        protected override HttpResponseMessage Send(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            ApplyUserAgent(request);
            return _innerInvoker.Send(request, cancellationToken);
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            ApplyUserAgent(request);
            return _innerInvoker.SendAsync(request, cancellationToken);
        }

        private void ApplyUserAgent(HttpRequestMessage request)
        {
            request.Headers.Remove("User-Agent");
            request.Headers.TryAddWithoutValidation("User-Agent", _userAgent);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _innerInvoker.Dispose();
            }
            base.Dispose(disposing);
        }
    }

    public void Dispose()
    {
        if (!DisposeHandler)
        {
            return;
        }
        if (_handler is IDisposable disposableHandler)
        {
            disposableHandler.Dispose();
        }
    }
}
