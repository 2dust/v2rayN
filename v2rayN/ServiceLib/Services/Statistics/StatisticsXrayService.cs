namespace ServiceLib.Services.Statistics;

public class StatisticsXrayService
{
    private const long linkBase = 1024;
    private Dictionary<string, (long Up, long Down)> _lastTraffic = [];
    private readonly Config _config;
    private CancellationTokenSource? _cts;
    private readonly Func<ServerSpeedItem, Task>? _updateFunc;
    private string Url => $"{Global.HttpProtocol}{Global.Loopback}:{AppManager.Instance.StatePort}/debug/vars";
    private static readonly string _tag = "StatisticsXrayService";

    public StatisticsXrayService(Config config, Func<ServerSpeedItem, Task> updateFunc)
    {
        _config = config;
        _updateFunc = updateFunc;

        Task.Run(Run);
    }

    public void Close()
    {
        try
        {
            _cts?.Cancel();
            _cts?.Dispose();
            _cts = null;
        }
        catch (Exception ex)
        {
            Logging.SaveLog(_tag, ex);
        }
    }

    private async Task Run()
    {
        Close();
        _cts = new CancellationTokenSource();
        var token = _cts.Token;

        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
        while (await timer.WaitForNextTickAsync(token).ConfigureAwait(false))
        {
            try
            {
                if (AppManager.Instance.RunningCoreType != ECoreType.Xray)
                {
                    continue;
                }

                //var result = await HttpClientHelper.Instance.TryGetAsync(Url, token);
                using var httpClient = HttpClientHelper.Instance.GetHttpClient(false);
                var result = await httpClient.GetStringAsync(Url, token).ConfigureAwait(false);
                if (result != null)
                {
                    var server = ParseOutput(result) ?? new ServerSpeedItem();
                    await _updateFunc!.Invoke(server);
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                break;
            }
            catch
            {
                await Task.Delay(3000, token).ConfigureAwait(false);
            }
        }
    }

    private ServerSpeedItem? ParseOutput(string result)
    {
        try
        {
            var source = JsonUtils.Deserialize<V2rayMetricsVars>(result);
            if (source?.stats?.outbound == null)
            {
                return null;
            }

            Dictionary<string, (long Up, long Down)> traffic = [];
            foreach (var key in source.stats.outbound.Keys.Cast<string>())
            {
                var value = source.stats.outbound[key];
                if (value == null)
                {
                    continue;
                }
                var state = JsonUtils.Deserialize<V2rayMetricsVarsLink>(value.ToString());
                traffic[key] = (state.uplink / linkBase, state.downlink / linkBase);
            }

            // Counters only go down when the core has been restarted
            if (_lastTraffic.Any(last => !traffic.TryGetValue(last.Key, out var current)
                || current.Up < last.Value.Up
                || current.Down < last.Value.Down))
            {
                _lastTraffic = [];
                return null;
            }

            ServerSpeedItem curItem = new();
            foreach (var (tag, current) in traffic)
            {
                var last = _lastTraffic.GetValueOrDefault(tag);
                var up = current.Up - last.Up;
                var down = current.Down - last.Down;

                if (tag.StartsWith(Global.ProxyTag))
                {
                    curItem.ProxyUp += up;
                    curItem.ProxyDown += down;
                }
                else if (tag == Global.DirectTag)
                {
                    curItem.DirectUp = up;
                    curItem.DirectDown = down;
                }
                else if (GetRoutedIndexId(tag) is { } indexId)
                {
                    curItem.ProxyUp += up;
                    curItem.ProxyDown += down;

                    var routed = curItem.RoutedServers.FirstOrDefault(t => t.IndexId == indexId);
                    if (routed == null)
                    {
                        routed = new() { IndexId = indexId };
                        curItem.RoutedServers.Add(routed);
                    }
                    routed.ProxyUp += up;
                    routed.ProxyDown += down;
                }
            }
            _lastTraffic = traffic;
            return curItem;
        }
        catch
        {
            // ignored
        }

        return null;
    }

    // Outbounds generated for routing rules are tagged "{IndexId}-proxy-{Remarks}"
    private static string? GetRoutedIndexId(string tag)
    {
        var pos = tag.IndexOf($"-{Global.ProxyTag}-", StringComparison.Ordinal);
        if (pos <= 0)
        {
            return null;
        }

        // Skip chain hops and custom outbounds, IndexId is always a number
        var indexId = tag[..pos];
        return long.TryParse(indexId, out _) ? indexId : null;
    }
}
