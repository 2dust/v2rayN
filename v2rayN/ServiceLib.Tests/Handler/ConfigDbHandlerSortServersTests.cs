using ServiceLib.Tests.CoreConfig;

namespace ServiceLib.Tests.Handler;

[NotInParallel]
public class ConfigDbHandlerSortServersTests
{
    [Test]
    public async Task SortServers_BySubRemarks_ShouldOrderBySubscriptionRemarks()
    {
        TestDatabase.Initialize();
        CoreConfigTestFactory.BindAppManagerConfig(CoreConfigTestFactory.CreateConfig(ECoreType.Xray));
        await ProfileExManager.Instance.Init();

        var prefix = Guid.NewGuid().ToString("N");
        var subZeta = new SubItem { Id = $"{prefix}-sub-1", Remarks = $"ZZZ-{prefix}", Url = "https://example.test/z" };
        var subAlpha = new SubItem { Id = $"{prefix}-sub-2", Remarks = $"AAA-{prefix}", Url = "https://example.test/a" };
        var profileZeta = CreateProfile($"{prefix}-p-z", subZeta.Id, "Node Z");
        var profileAlpha = CreateProfile($"{prefix}-p-a", subAlpha.Id, "Node A");

        await SQLiteHelper.Instance.InsertAllAsync([subZeta, subAlpha]);
        await SQLiteHelper.Instance.InsertAllAsync([profileZeta, profileAlpha]);
        try
        {
            await (await ConfigDbHandler.SortServers(string.Empty, nameof(EServerColName.SubRemarks), asc: true)).Should().BeEqualTo(0);
            var alphaAsc = ProfileExManager.Instance.GetSort(profileAlpha.IndexId);
            var zetaAsc = ProfileExManager.Instance.GetSort(profileZeta.IndexId);
            await (alphaAsc < zetaAsc).Should().BeTrue();

            await (await ConfigDbHandler.SortServers(string.Empty, nameof(EServerColName.SubRemarks), asc: false)).Should().BeEqualTo(0);
            var alphaDesc = ProfileExManager.Instance.GetSort(profileAlpha.IndexId);
            var zetaDesc = ProfileExManager.Instance.GetSort(profileZeta.IndexId);
            await (zetaDesc < alphaDesc).Should().BeTrue();
        }
        finally
        {
            await SQLiteHelper.Instance.DeleteAsync(profileZeta);
            await SQLiteHelper.Instance.DeleteAsync(profileAlpha);
            await SQLiteHelper.Instance.DeleteAsync(subZeta);
            await SQLiteHelper.Instance.DeleteAsync(subAlpha);
        }
    }

    [Test]
    public async Task SortServers_ByDelayVal_ShouldPlaceFailedAndUntestedNodesAfterValidNodes()
    {
        TestDatabase.Initialize();
        CoreConfigTestFactory.BindAppManagerConfig(CoreConfigTestFactory.CreateConfig(ECoreType.Xray));
        await ProfileExManager.Instance.Init();

        var prefix = Guid.NewGuid().ToString("N");
        var subId = $"{prefix}-sub-delay";
        var failed = CreateProfile($"{prefix}-failed", subId, "Failed");
        var untested = CreateProfile($"{prefix}-untested", subId, "Untested");
        var slow = CreateProfile($"{prefix}-slow", subId, "Slow");
        var fast = CreateProfile($"{prefix}-fast", subId, "Fast");

        await SQLiteHelper.Instance.InsertAllAsync([failed, untested, slow, fast]);
        ProfileExManager.Instance.SetTestDelay(failed.IndexId, -1);
        ProfileExManager.Instance.SetTestDelay(untested.IndexId, 0);
        ProfileExManager.Instance.SetTestDelay(slow.IndexId, 250);
        ProfileExManager.Instance.SetTestDelay(fast.IndexId, 45);
        ProfileExManager.Instance.SetSort(failed.IndexId, 0);
        ProfileExManager.Instance.SetSort(untested.IndexId, 0);
        ProfileExManager.Instance.SetSort(slow.IndexId, 1);
        ProfileExManager.Instance.SetSort(fast.IndexId, 2);
        try
        {
            await (await ConfigDbHandler.SortServers(subId, nameof(EServerColName.DelayVal), asc: true)).Should().BeEqualTo(0);

            var fastSort = ProfileExManager.Instance.GetSort(fast.IndexId);
            var slowSort = ProfileExManager.Instance.GetSort(slow.IndexId);
            var untestedSort = ProfileExManager.Instance.GetSort(untested.IndexId);
            var failedSort = ProfileExManager.Instance.GetSort(failed.IndexId);

            await (fastSort < slowSort).Should().BeTrue();
            await (slowSort < untestedSort).Should().BeTrue();
            await (slowSort < failedSort).Should().BeTrue();
        }
        finally
        {
            await SQLiteHelper.Instance.DeleteAsync(failed);
            await SQLiteHelper.Instance.DeleteAsync(untested);
            await SQLiteHelper.Instance.DeleteAsync(slow);
            await SQLiteHelper.Instance.DeleteAsync(fast);
        }
    }

    [Test]
    public async Task SortServers_BySpeedVal_ShouldPlaceFailedAndUntestedNodesAfterValidNodes()
    {
        TestDatabase.Initialize();
        CoreConfigTestFactory.BindAppManagerConfig(CoreConfigTestFactory.CreateConfig(ECoreType.Xray));
        await ProfileExManager.Instance.Init();

        var prefix = Guid.NewGuid().ToString("N");
        var subId = $"{prefix}-sub-speed";
        var failed = CreateProfile($"{prefix}-failed", subId, "Failed");
        var untested = CreateProfile($"{prefix}-untested", subId, "Untested");
        var slow = CreateProfile($"{prefix}-slow", subId, "Slow");
        var fast = CreateProfile($"{prefix}-fast", subId, "Fast");

        await SQLiteHelper.Instance.InsertAllAsync([failed, untested, slow, fast]);
        ProfileExManager.Instance.SetTestSpeed(failed.IndexId, -1m);
        ProfileExManager.Instance.SetTestSpeed(untested.IndexId, 0m);
        ProfileExManager.Instance.SetTestSpeed(slow.IndexId, 8.5m);
        ProfileExManager.Instance.SetTestSpeed(fast.IndexId, 42.0m);
        ProfileExManager.Instance.SetSort(failed.IndexId, 1);
        ProfileExManager.Instance.SetSort(untested.IndexId, 2);
        ProfileExManager.Instance.SetSort(slow.IndexId, 3);
        ProfileExManager.Instance.SetSort(fast.IndexId, 4);
        try
        {
            await (await ConfigDbHandler.SortServers(subId, nameof(EServerColName.SpeedVal), asc: false)).Should().BeEqualTo(0);

            var fastSort = ProfileExManager.Instance.GetSort(fast.IndexId);
            var slowSort = ProfileExManager.Instance.GetSort(slow.IndexId);
            var untestedSort = ProfileExManager.Instance.GetSort(untested.IndexId);
            var failedSort = ProfileExManager.Instance.GetSort(failed.IndexId);

            await (fastSort < slowSort).Should().BeTrue();
            await (slowSort < untestedSort).Should().BeTrue();
            await (slowSort < failedSort).Should().BeTrue();
        }
        finally
        {
            await SQLiteHelper.Instance.DeleteAsync(failed);
            await SQLiteHelper.Instance.DeleteAsync(untested);
            await SQLiteHelper.Instance.DeleteAsync(slow);
            await SQLiteHelper.Instance.DeleteAsync(fast);
        }
    }

    [Test]
    public async Task SortServers_ByLast30DaysTraffic_ShouldOrderByRolling30DayCounters()
    {
        TestDatabase.Initialize();
        var config = CoreConfigTestFactory.CreateConfig(ECoreType.Xray);
        config.GuiItem.EnableStatistics = true;
        config.GuiItem.DisplayRealTimeSpeed = false;
        CoreConfigTestFactory.BindAppManagerConfig(config);
        await ProfileExManager.Instance.Init();

        var prefix = Guid.NewGuid().ToString("N");
        var subId = $"{prefix}-sub-stats30";
        var low = CreateProfile($"{prefix}-low", subId, "Low");
        var mid = CreateProfile($"{prefix}-mid", subId, "Mid");
        var high = CreateProfile($"{prefix}-high", subId, "High");

        var today = DateTime.Now.Date;
        var todayTicks = today.Ticks;
        var yesterday = today.AddDays(-1);
        var statLow = new ServerStatItem
        {
            IndexId = low.IndexId,
            TodayUp = 20,
            TodayDown = 300,
            DailyStats = $"{yesterday:yyyyMMdd}:80:600",
            Last30DaysUp = 100,
            Last30DaysDown = 900,
            DateNow = todayTicks,
        };
        var statMid = new ServerStatItem
        {
            IndexId = mid.IndexId,
            TodayUp = 100,
            TodayDown = 200,
            DailyStats = $"{yesterday:yyyyMMdd}:400:300",
            Last30DaysUp = 500,
            Last30DaysDown = 500,
            DateNow = todayTicks,
        };
        var statHigh = new ServerStatItem
        {
            IndexId = high.IndexId,
            TodayUp = 300,
            TodayDown = 40,
            DailyStats = $"{yesterday:yyyyMMdd}:600:60",
            Last30DaysUp = 900,
            Last30DaysDown = 100,
            DateNow = todayTicks,
        };

        await SQLiteHelper.Instance.InsertAllAsync([low, mid, high]);
        await SQLiteHelper.Instance.InsertAllAsync([statLow, statMid, statHigh]);
        try
        {
            await StatisticsManager.Instance.Init(config, static _ => Task.CompletedTask);

            await (await ConfigDbHandler.SortServers(subId, nameof(EServerColName.Last30DaysUp), asc: true)).Should().BeEqualTo(0);
            await (ProfileExManager.Instance.GetSort(low.IndexId) < ProfileExManager.Instance.GetSort(mid.IndexId)).Should().BeTrue();
            await (ProfileExManager.Instance.GetSort(mid.IndexId) < ProfileExManager.Instance.GetSort(high.IndexId)).Should().BeTrue();

            await (await ConfigDbHandler.SortServers(subId, nameof(EServerColName.Last30DaysUp), asc: false)).Should().BeEqualTo(0);
            await (ProfileExManager.Instance.GetSort(high.IndexId) < ProfileExManager.Instance.GetSort(mid.IndexId)).Should().BeTrue();
            await (ProfileExManager.Instance.GetSort(mid.IndexId) < ProfileExManager.Instance.GetSort(low.IndexId)).Should().BeTrue();

            await (await ConfigDbHandler.SortServers(subId, nameof(EServerColName.Last30DaysDown), asc: true)).Should().BeEqualTo(0);
            await (ProfileExManager.Instance.GetSort(high.IndexId) < ProfileExManager.Instance.GetSort(mid.IndexId)).Should().BeTrue();
            await (ProfileExManager.Instance.GetSort(mid.IndexId) < ProfileExManager.Instance.GetSort(low.IndexId)).Should().BeTrue();

            await (await ConfigDbHandler.SortServers(subId, nameof(EServerColName.Last30DaysDown), asc: false)).Should().BeEqualTo(0);
            await (ProfileExManager.Instance.GetSort(low.IndexId) < ProfileExManager.Instance.GetSort(mid.IndexId)).Should().BeTrue();
            await (ProfileExManager.Instance.GetSort(mid.IndexId) < ProfileExManager.Instance.GetSort(high.IndexId)).Should().BeTrue();
        }
        finally
        {
            StatisticsManager.Instance.Close();
            await SQLiteHelper.Instance.DeleteAsync(statLow);
            await SQLiteHelper.Instance.DeleteAsync(statMid);
            await SQLiteHelper.Instance.DeleteAsync(statHigh);
            await SQLiteHelper.Instance.DeleteAsync(low);
            await SQLiteHelper.Instance.DeleteAsync(mid);
            await SQLiteHelper.Instance.DeleteAsync(high);
        }
    }

    private static ProfileItem CreateProfile(string indexId, string subid, string remarks) => new()
    {
        IndexId = indexId,
        ConfigType = EConfigType.VLESS,
        Remarks = remarks,
        Address = "example.test",
        Port = 443,
        Subid = subid,
    };
}
