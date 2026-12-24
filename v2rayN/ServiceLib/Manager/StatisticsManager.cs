namespace ServiceLib.Manager;

public class StatisticsManager
{
    private static readonly Lazy<StatisticsManager> instance = new(() => new());
    public static StatisticsManager Instance => instance.Value;

    private Config _config;
    private List<ServerStatItem> _lstServerStat;
    private Func<ServerSpeedItem, Task>? _updateFunc;

    private StatisticsXrayService? _statisticsXray;
    private StatisticsSingboxService? _statisticsSingbox;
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
        var activeUp = server.ProxyUp;
        var activeDown = server.ProxyDown;
        foreach (var routed in server.RoutedServers)
        {
            activeUp -= routed.ProxyUp;
            activeDown -= routed.ProxyDown;
            await AddTraffic(routed, routed.ProxyUp, routed.ProxyDown);
        }

        server.IndexId = _config.IndexId;
        await AddTraffic(server, activeUp, activeDown);
        await _updateFunc?.Invoke(server);
    }

    private async Task AddTraffic(ServerSpeedItem server, long up, long down)
    {
        var serverStatItem = await GetServerStatItem(server.IndexId);
        serverStatItem.TodayUp += up;
        serverStatItem.TodayDown += down;
        serverStatItem.TotalUp += up;
        serverStatItem.TotalDown += down;

        server.TodayUp = serverStatItem.TodayUp;
        server.TodayDown = serverStatItem.TodayDown;
        server.TotalUp = serverStatItem.TotalUp;
        server.TotalDown = serverStatItem.TotalDown;
    }

    private async Task<ServerStatItem> GetServerStatItem(string indexId)
    {
        var ticks = DateTime.Now.Date.Ticks;
        var serverStatItem = _lstServerStat.FirstOrDefault(t => t.IndexId == indexId);
        if (serverStatItem == null)
        {
            serverStatItem = new ServerStatItem
            {
                IndexId = indexId,
                TotalUp = 0,
                TotalDown = 0,
                TodayUp = 0,
                TodayDown = 0,
                DateNow = ticks
            };
            await SQLiteHelper.Instance.ReplaceAsync(serverStatItem);
            _lstServerStat.Add(serverStatItem);
        }

        if (serverStatItem.DateNow != ticks)
        {
            serverStatItem.TodayUp = 0;
            serverStatItem.TodayDown = 0;
            serverStatItem.DateNow = ticks;
        }
        return serverStatItem;
    }
}
