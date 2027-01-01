using System.Globalization;

namespace ServiceLib.Manager;

public class StatisticsManager
{
    internal const int RollingWindowDays = 30;
    private const string DailyDateFormat = "yyyyMMdd";

    private static readonly Lazy<StatisticsManager> instance = new(() => new());
    public static StatisticsManager Instance => instance.Value;

    private Config _config;
    private ServerStatItem? _serverStatItem;
    private List<ServerStatItem> _lstServerStat;
    private Func<ServerSpeedItem, Task>? _updateFunc;
    private readonly Lock _rolloverLock = new();
    private long _lastRolloverDateTicks;

    private StatisticsXrayService? _statisticsXray;
    private StatisticsSingboxService? _statisticsSingbox;
    private static readonly string _tag = "StatisticsHandler";

    internal Func<DateTime> NowFunc { get; set; } = static () => DateTime.Now;

    public List<ServerStatItem> ServerStat
    {
        get
        {
            EnsureRolloverForToday();
            return _lstServerStat;
        }
    }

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
        Volatile.Write(ref _lastRolloverDateTicks, 0);
    }

    public async Task SaveTo()
    {
        try
        {
            if (_lstServerStat != null)
            {
                EnsureRolloverForToday();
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
        if (toStat == null)
        {
            return;
        }

        toStat.IndexId = toIndexId;
        toStat.DailyStats = stat.DailyStats;
        await SQLiteHelper.Instance.ReplaceAsync(toStat);
        _lstServerStat.Add(toStat);
    }

    internal static bool NormalizeServerStatItem(ServerStatItem item, DateTime todayDate)
    {
        var today = todayDate.Date;
        var todayTicks = today.Ticks;
        var minDate = today.AddDays(-(RollingWindowDays - 1));

        var origTodayUp = item.TodayUp;
        var origTodayDown = item.TodayDown;
        var origLast30DaysUp = item.Last30DaysUp;
        var origLast30DaysDown = item.Last30DaysDown;
        var origDateNow = item.DateNow;
        var origDailyStats = item.DailyStats;

        var dailyMap = ParseDailyStats(item.DailyStats);

        if (item.DateNow != todayTicks)
        {
            if ((item.DateNow > DateTime.MinValue.Ticks) && (item.DateNow <= DateTime.MaxValue.Ticks))
            {
                var prevDate = new DateTime(item.DateNow).Date;
                if ((prevDate >= minDate) && (prevDate < today) && ((item.TodayUp > 0) || (item.TodayDown > 0)))
                {
                    AddDailyTraffic(dailyMap, prevDate, Math.Max(0, item.TodayUp), Math.Max(0, item.TodayDown));
                }
            }

            item.TodayUp = 0;
            item.TodayDown = 0;
            item.DateNow = todayTicks;
        }

        if (dailyMap.Remove(today, out var sameDayTraffic))
        {
            item.TodayUp = Math.Max(0, item.TodayUp) + Math.Max(0, sameDayTraffic.Up);
            item.TodayDown = Math.Max(0, item.TodayDown) + Math.Max(0, sameDayTraffic.Down);
        }

        var expiredKeys = dailyMap.Keys
            .Where(date => (date < minDate) || (date >= today))
            .ToList();
        foreach (var key in expiredKeys)
        {
            dailyMap.Remove(key);
        }

        long priorUp = 0;
        long priorDown = 0;
        foreach (var entry in dailyMap.Values)
        {
            priorUp += Math.Max(0, entry.Up);
            priorDown += Math.Max(0, entry.Down);
        }

        var newDailyStats = FormatDailyStats(dailyMap);
        var newLast30DaysUp = priorUp + Math.Max(0, item.TodayUp);
        var newLast30DaysDown = priorDown + Math.Max(0, item.TodayDown);

        item.DailyStats = newDailyStats;
        item.Last30DaysUp = newLast30DaysUp;
        item.Last30DaysDown = newLast30DaysDown;

        return (item.TodayUp != origTodayUp)
            || (item.TodayDown != origTodayDown)
            || (item.Last30DaysUp != origLast30DaysUp)
            || (item.Last30DaysDown != origLast30DaysDown)
            || (item.DateNow != origDateNow)
            || (!string.Equals(item.DailyStats, origDailyStats, StringComparison.Ordinal));
    }

    private static Dictionary<DateTime, (long Up, long Down)> ParseDailyStats(string? dailyStats)
    {
        var map = new Dictionary<DateTime, (long Up, long Down)>();
        if (string.IsNullOrWhiteSpace(dailyStats))
        {
            return map;
        }

        var segments = dailyStats.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        foreach (var segment in segments)
        {
            var parts = segment.Split(':');
            if (parts.Length != 3)
            {
                continue;
            }

            if (!DateTime.TryParseExact(parts[0], DailyDateFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
            {
                continue;
            }

            if (!long.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var up)
                || !long.TryParse(parts[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out var down))
            {
                continue;
            }

            var safeUp = Math.Max(0, up);
            var safeDown = Math.Max(0, down);
            if ((safeUp == 0) && (safeDown == 0))
            {
                continue;
            }

            AddDailyTraffic(map, date.Date, safeUp, safeDown);
        }

        return map;
    }

    private static void AddDailyTraffic(Dictionary<DateTime, (long Up, long Down)> map, DateTime date, long up, long down)
    {
        if (map.TryGetValue(date, out var existing))
        {
            map[date] = (existing.Up + up, existing.Down + down);
        }
        else
        {
            map[date] = (up, down);
        }
    }

    private static string FormatDailyStats(Dictionary<DateTime, (long Up, long Down)> map)
    {
        if (map.Count == 0)
        {
            return string.Empty;
        }

        var entries = map
            .Where(kv => (kv.Value.Up > 0) || (kv.Value.Down > 0))
            .OrderBy(kv => kv.Key)
            .Select(kv => string.Format(
                CultureInfo.InvariantCulture,
                "{0:" + DailyDateFormat + "}:{1}:{2}",
                kv.Key,
                kv.Value.Up,
                kv.Value.Down));

        return string.Join(';', entries);
    }

    private void EnsureRolloverForToday()
    {
        var today = NowFunc().Date;
        var todayTicks = today.Ticks;
        if (Volatile.Read(ref _lastRolloverDateTicks) == todayTicks)
        {
            return;
        }

        lock (_rolloverLock)
        {
            if (Volatile.Read(ref _lastRolloverDateTicks) == todayTicks)
            {
                return;
            }

            if (_lstServerStat != null)
            {
                foreach (var item in _lstServerStat)
                {
                    NormalizeServerStatItem(item, today);
                }
            }

            Volatile.Write(ref _lastRolloverDateTicks, todayTicks);
        }
    }

    private async Task InitData()
    {
        await SQLiteHelper.Instance.ExecuteAsync($"delete from ServerStatItem where indexId not in ( select indexId from ProfileItem )");

        _lstServerStat = await SQLiteHelper.Instance.TableAsync<ServerStatItem>().ToListAsync();

        var today = NowFunc().Date;
        var dirtyItems = new List<ServerStatItem>();
        foreach (var item in _lstServerStat)
        {
            if (NormalizeServerStatItem(item, today))
            {
                dirtyItems.Add(item);
            }
        }

        Volatile.Write(ref _lastRolloverDateTicks, today.Ticks);

        if (dirtyItems.Count > 0)
        {
            await SQLiteHelper.Instance.UpdateAllAsync(dirtyItems);
        }
    }

    private async Task UpdateServerStatHandler(ServerSpeedItem server)
    {
        await UpdateServerStat(server);
    }

    private async Task UpdateServerStat(ServerSpeedItem server)
    {
        await GetServerStatItem(_config.IndexId);

        if (_serverStatItem is null)
        {
            return;
        }
        if ((server.ProxyUp != 0) || (server.ProxyDown != 0))
        {
            _serverStatItem.TodayUp += server.ProxyUp;
            _serverStatItem.TodayDown += server.ProxyDown;
            _serverStatItem.Last30DaysUp += server.ProxyUp;
            _serverStatItem.Last30DaysDown += server.ProxyDown;
            _serverStatItem.TotalUp += server.ProxyUp;
            _serverStatItem.TotalDown += server.ProxyDown;
        }

        server.IndexId = _config.IndexId;
        server.TodayUp = _serverStatItem.TodayUp;
        server.TodayDown = _serverStatItem.TodayDown;
        server.Last30DaysUp = _serverStatItem.Last30DaysUp;
        server.Last30DaysDown = _serverStatItem.Last30DaysDown;
        server.TotalUp = _serverStatItem.TotalUp;
        server.TotalDown = _serverStatItem.TotalDown;
        if (_updateFunc != null)
        {
            await _updateFunc.Invoke(server);
        }
    }

    private async Task GetServerStatItem(string indexId)
    {
        var today = NowFunc().Date;
        var ticks = today.Ticks;
        EnsureRolloverForToday();

        if ((_serverStatItem != null) && (_serverStatItem.IndexId != indexId))
        {
            _serverStatItem = null;
        }

        if (_serverStatItem == null)
        {
            _serverStatItem = _lstServerStat.FirstOrDefault(t => t.IndexId == indexId);
            if (_serverStatItem == null)
            {
                _serverStatItem = new ServerStatItem
                {
                    IndexId = indexId,
                    TotalUp = 0,
                    TotalDown = 0,
                    TodayUp = 0,
                    TodayDown = 0,
                    Last30DaysUp = 0,
                    Last30DaysDown = 0,
                    DateNow = ticks,
                    DailyStats = string.Empty
                };
                await SQLiteHelper.Instance.ReplaceAsync(_serverStatItem);
                _lstServerStat.Add(_serverStatItem);
            }
        }

        if (_serverStatItem.DateNow != ticks)
        {
            NormalizeServerStatItem(_serverStatItem, today);
        }
    }
}
