namespace ServiceLib.Services.Statistics;

public class StatisticsXrayService
{
    private const long linkBase = 1024;
    private ServerSpeedItem _serverSpeedItem = new();
    private Dictionary<string, (long Up, long Down)> _nodeTagTotals = [];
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
                    var server = await ParseOutput(result) ?? new ServerSpeedItem();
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

    private async Task<ServerSpeedItem?> ParseOutput(string result)
    {
        try
        {
            var source = JsonUtils.Deserialize<V2rayMetricsVars>(result);
            if (source?.stats?.outbound == null)
            {
                return null;
            }

            var tagMap = await StatisticsManager.Instance.GetProxyTagMapAsync();
            ServerSpeedItem server = new();
            Dictionary<string, (long Up, long Down)> currentTags = [];
            foreach (var key in source.stats.outbound.Keys.Cast<string>())
            {
                var value = source.stats.outbound[key];
                if (value == null)
                {
                    continue;
                }
                var state = JsonUtils.Deserialize<V2rayMetricsVarsLink>(value.ToString());

                if (key.StartsWith(Global.ProxyTag))
                {
                    var up = state.uplink / linkBase;
                    var down = state.downlink / linkBase;
                    server.ProxyUp += up;
                    server.ProxyDown += down;
                    currentTags[key] = (up, down);
                }
                else if (key == Global.DirectTag)
                {
                    server.DirectUp = state.uplink / linkBase;
                    server.DirectDown = state.downlink / linkBase;
                }
            }

            if (server.DirectDown < _serverSpeedItem.DirectDown || server.ProxyDown < _serverSpeedItem.ProxyDown)
            {
                _serverSpeedItem = new();
                _nodeTagTotals = [];
                return null;
            }

            ServerSpeedItem curItem = new()
            {
                ProxyUp = server.ProxyUp - _serverSpeedItem.ProxyUp,
                ProxyDown = server.ProxyDown - _serverSpeedItem.ProxyDown,
                DirectUp = server.DirectUp - _serverSpeedItem.DirectUp,
                DirectDown = server.DirectDown - _serverSpeedItem.DirectDown,
            };

            // Xray keeps a counter per outbound tag, so the node that actually carried the
            // traffic can be identified even when routing goes through a balancer.
            var perNode = new Dictionary<string, (long Up, long Down)>();
            foreach (var (tag, totals) in currentTags)
            {
                (long Up, long Down) previous = _nodeTagTotals.GetValueOrDefault(tag, (0L, 0L));
                var up = totals.Up - previous.Up;
                var down = totals.Down - previous.Down;
                if (up < 0 || down < 0 || !tagMap.TryGetValue(tag, out var indexId))
                {
                    continue;
                }
                (long Up, long Down) old = perNode.GetValueOrDefault(indexId, (0L, 0L));
                perNode[indexId] = (old.Up + up, old.Down + down);
            }
            curItem.NodeTraffic = perNode.Select(t => new NodeTrafficDelta(t.Key, t.Value.Up, t.Value.Down)).ToList();

            _nodeTagTotals = currentTags;
            _serverSpeedItem = server;
            return curItem;
        }
        catch
        {
            // ignored
        }

        return null;
    }
}
