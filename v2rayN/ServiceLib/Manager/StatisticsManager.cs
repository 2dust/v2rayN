namespace ServiceLib.Manager;

public class StatisticsManager
{
    private static readonly Lazy<StatisticsManager> instance = new(() => new());
    public static StatisticsManager Instance => instance.Value;

    private Config _config;
    private ServerStatItem? _serverStatItem;
    private List<ServerStatItem> _lstServerStat;
    private Func<ServerSpeedItem, Task>? _updateFunc;

    private StatisticsXrayService? _statisticsXray;
    private StatisticsSingboxService? _statisticsSingbox;
    private Dictionary<string, string> _proxyTagMap = [];
    private DateTime _proxyTagMapTime = DateTime.MinValue;
    private static readonly string _tag = "StatisticsHandler";
    public List<ServerStatItem> ServerStat => _lstServerStat;

    public async Task Init(Config config, Func<ServerSpeedItem, Task> updateFunc)
    {
        _config = config;
        _updateFunc = updateFunc;
        if (config.GuiItem.EnableStatistics || _config.GuiItem.DisplayRealTimeSpeed)
        {
            await InitData();

            _statisticsXray = new StatisticsXrayService(config, UpdateServerStatHandler);
            _statisticsSingbox = new StatisticsSingboxService(config, UpdateServerStatHandler);
        }
    }

    public void Close()
    {
        try
        {
            _statisticsXray?.Close();
            _statisticsSingbox?.Close();
        }
        catch (Exception ex)
        {
            Logging.SaveLog(_tag, ex);
        }
    }

    public async Task ClearAllServerStatistics()
    {
        await SQLiteHelper.Instance.ExecuteAsync($"delete from ServerStatItem ");
        _serverStatItem = null;
        _lstServerStat = [];
    }

    public async Task SaveTo()
    {
        try
        {
            if (_lstServerStat != null)
            {
                await SQLiteHelper.Instance.UpdateAllAsync(_lstServerStat);
            }
        }
        catch (Exception ex)
        {
            Logging.SaveLog(_tag, ex);
        }
    }

    public async Task CloneServerStatItem(string indexId, string toIndexId)
    {
        if (_lstServerStat == null)
        {
            return;
        }

        if (indexId == toIndexId)
        {
            return;
        }

        var stat = _lstServerStat.FirstOrDefault(t => t.IndexId == indexId);
        if (stat == null)
        {
            return;
        }

        var toStat = JsonUtils.DeepCopy(stat);
        toStat.IndexId = toIndexId;
        await SQLiteHelper.Instance.ReplaceAsync(toStat);
        _lstServerStat.Add(toStat);
    }

    private async Task InitData()
    {
        await SQLiteHelper.Instance.ExecuteAsync($"delete from ServerStatItem where indexId not in ( select indexId from ProfileItem )");

        var ticks = DateTime.Now.Date.Ticks;
        await SQLiteHelper.Instance.ExecuteAsync($"update ServerStatItem set todayUp = 0,todayDown=0,dateNow={ticks} where dateNow<>{ticks}");

        _lstServerStat = await SQLiteHelper.Instance.TableAsync<ServerStatItem>().ToListAsync();
    }

    private async Task UpdateServerStatHandler(ServerSpeedItem server)
    {
        await UpdateServerStat(server);
    }

    private async Task UpdateServerStat(ServerSpeedItem server)
    {
        // The active profile (which may be a policy group) keeps the historical total.
        _serverStatItem = await GetServerStatItem(_config.IndexId);
        if (_serverStatItem is null)
        {
            return;
        }
        if (server.ProxyUp != 0 || server.ProxyDown != 0)
        {
            _serverStatItem.TodayUp += server.ProxyUp;
            _serverStatItem.TodayDown += server.ProxyDown;
            _serverStatItem.TotalUp += server.ProxyUp;
            _serverStatItem.TotalDown += server.ProxyDown;
        }

        server.IndexId = _config.IndexId;
        server.TodayUp = _serverStatItem.TodayUp;
        server.TodayDown = _serverStatItem.TodayDown;
        server.TotalUp = _serverStatItem.TotalUp;
        server.TotalDown = _serverStatItem.TotalDown;
        await _updateFunc?.Invoke(server);

        // The same traffic is also credited to the outbound that actually carried it.
        if (server.NodeTraffic is not { Count: > 0 })
        {
            return;
        }
        foreach (var node in server.NodeTraffic)
        {
            if (node.IndexId == _config.IndexId)
            {
                continue;
            }
            var nodeStat = await GetServerStatItem(node.IndexId);
            if (nodeStat is null)
            {
                continue;
            }
            nodeStat.TodayUp += node.Up;
            nodeStat.TodayDown += node.Down;
            nodeStat.TotalUp += node.Up;
            nodeStat.TotalDown += node.Down;
            await _updateFunc?.Invoke(new ServerSpeedItem
            {
                IndexId = node.IndexId,
                IsNodeStat = true,
                ProxyUp = node.Up,
                ProxyDown = node.Down,
                TodayUp = nodeStat.TodayUp,
                TodayDown = nodeStat.TodayDown,
                TotalUp = nodeStat.TotalUp,
                TotalDown = nodeStat.TotalDown,
            });
        }
    }

    /// <summary>
    /// Maps generated outbound tags (proxy-1-name, proxy-2-name, ...) back to profile ids.
    /// Rebuilt occasionally because a subscription update can replace the group members.
    /// </summary>
    public async Task<Dictionary<string, string>> GetProxyTagMapAsync()
    {
        if (_proxyTagMapTime > DateTime.MinValue && DateTime.Now - _proxyTagMapTime < TimeSpan.FromSeconds(30))
        {
            return _proxyTagMap;
        }
        _proxyTagMapTime = DateTime.Now;
        _proxyTagMap = [];
        if (_config.IndexId.IsNullOrEmpty())
        {
            return _proxyTagMap;
        }
        var active = await ConfigDbQuery.GetProfileItem(_config.IndexId);
        if (active is null || active.ConfigType != EConfigType.PolicyGroup)
        {
            return _proxyTagMap;
        }

        var (members, _) = await GroupProfileManager.GetChildProfileItems(active);
        members = PolicyGroupProbeManager.Instance.FilterDegraded(members.Where(t => !t.ConfigType.IsGroupType()).ToList());
        for (var i = 0; i < members.Count; i++)
        {
            _proxyTagMap[$"{Global.ProxyTag}-{i + 1}-{members[i].Remarks}"] = members[i].IndexId;
        }
        return _proxyTagMap;
    }

    private async Task<ServerStatItem?> GetServerStatItem(string indexId)
    {
        if (indexId.IsNullOrEmpty())
        {
            return null;
        }
        var ticks = DateTime.Now.Date.Ticks;
        var serverStat = _lstServerStat.FirstOrDefault(t => t.IndexId == indexId);
        if (serverStat is null)
        {
            serverStat = new ServerStatItem
            {
                IndexId = indexId,
                TotalUp = 0,
                TotalDown = 0,
                TodayUp = 0,
                TodayDown = 0,
                DateNow = ticks
            };
            await SQLiteHelper.Instance.ReplaceAsync(serverStat);
            _lstServerStat.Add(serverStat);
        }

        if (serverStat.DateNow != ticks)
        {
            serverStat.TodayUp = 0;
            serverStat.TodayDown = 0;
            serverStat.DateNow = ticks;
        }
        return serverStat;
    }
}
