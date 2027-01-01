using ServiceLib.Tests.CoreConfig;

namespace ServiceLib.Tests.Manager;

[NotInParallel]
public class StatisticsManagerTests
{
    [Test]
    public async Task NormalizeServerStatItem_Rolling30Days_ShouldInclude30CalendarDaysAndExpireDay31()
    {
        var startDate = new DateTime(2026, 1, 1);
        var item = new ServerStatItem
        {
            IndexId = "rolling-node",
            DateNow = startDate.Ticks,
            TodayUp = 10,
            TodayDown = 100,
            TotalUp = 10,
            TotalDown = 100,
            DailyStats = string.Empty,
        };

        for (var day = 0; day < 35; day++)
        {
            var currentDate = startDate.AddDays(day);
            if (day > 0)
            {
                StatisticsManager.NormalizeServerStatItem(item, currentDate);
                var dailyUp = (day + 1) * 10L;
                var dailyDown = (day + 1) * 100L;
                item.TodayUp = dailyUp;
                item.TodayDown = dailyDown;
                item.TotalUp += dailyUp;
                item.TotalDown += dailyDown;
            }

            StatisticsManager.NormalizeServerStatItem(item, currentDate);

            var windowStartDay = Math.Max(0, day - (StatisticsManager.RollingWindowDays - 1));
            long expectedUp = 0;
            long expectedDown = 0;
            for (var d = windowStartDay; d <= day; d++)
            {
                expectedUp += (d + 1) * 10L;
                expectedDown += (d + 1) * 100L;
            }

            await item.Last30DaysUp.Should().BeEqualTo(expectedUp);
            await item.Last30DaysDown.Should().BeEqualTo(expectedDown);
            await item.DateNow.Should().BeEqualTo(currentDate.Ticks);
        }

        // Day 35 (index 34): window covers days 5..34 (values 6..35)
        await item.TotalUp.Should().BeEqualTo(Enumerable.Range(1, 35).Sum(n => n * 10L));
        await item.TotalDown.Should().BeEqualTo(Enumerable.Range(1, 35).Sum(n => n * 100L));
        await (item.Last30DaysUp < item.TotalUp).Should().BeTrue();
        await (item.Last30DaysDown < item.TotalDown).Should().BeTrue();
    }

    [Test]
    public async Task NormalizeServerStatItem_SameDayReload_ShouldNotDoubleCountTodayTraffic()
    {
        var today = new DateTime(2026, 6, 15);
        var yesterday = today.AddDays(-1);
        var item = new ServerStatItem
        {
            IndexId = "same-day-node",
            DateNow = today.Ticks,
            TodayUp = 250,
            TodayDown = 500,
            TotalUp = 1000,
            TotalDown = 2000,
            DailyStats = $"{yesterday:yyyyMMdd}:100:200",
        };

        var firstChanged = StatisticsManager.NormalizeServerStatItem(item, today);
        await firstChanged.Should().BeTrue();
        await item.TodayUp.Should().BeEqualTo(250);
        await item.TodayDown.Should().BeEqualTo(500);
        await item.Last30DaysUp.Should().BeEqualTo(350);
        await item.Last30DaysDown.Should().BeEqualTo(700);
        await item.DailyStats.Should().BeEqualTo($"{yesterday:yyyyMMdd}:100:200");

        var secondChanged = StatisticsManager.NormalizeServerStatItem(item, today);
        await secondChanged.Should().BeFalse();
        await item.TodayUp.Should().BeEqualTo(250);
        await item.TodayDown.Should().BeEqualTo(500);
        await item.Last30DaysUp.Should().BeEqualTo(350);
        await item.Last30DaysDown.Should().BeEqualTo(700);
    }

    [Test]
    public async Task NormalizeServerStatItem_LegacyUpgrade_ShouldSeedFromExistingTodayTrafficAndHandleExpiredDates()
    {
        var today = new DateTime(2026, 6, 15);

        // Case 1: legacy row from today
        var legacyToday = new ServerStatItem
        {
            IndexId = "legacy-today",
            DateNow = today.Ticks,
            TodayUp = 300,
            TodayDown = 600,
            TotalUp = 900,
            TotalDown = 1800,
            DailyStats = null,
            Last30DaysUp = 0,
            Last30DaysDown = 0,
        };
        StatisticsManager.NormalizeServerStatItem(legacyToday, today);
        await legacyToday.TodayUp.Should().BeEqualTo(300);
        await legacyToday.TodayDown.Should().BeEqualTo(600);
        await legacyToday.Last30DaysUp.Should().BeEqualTo(300);
        await legacyToday.Last30DaysDown.Should().BeEqualTo(600);
        await legacyToday.DailyStats.Should().BeEqualTo(string.Empty);

        // Case 2: legacy row from 5 days ago (inside 30-day window)
        var fiveDaysAgo = today.AddDays(-5);
        var legacyRecent = new ServerStatItem
        {
            IndexId = "legacy-recent",
            DateNow = fiveDaysAgo.Ticks,
            TodayUp = 400,
            TodayDown = 800,
            TotalUp = 1000,
            TotalDown = 2000,
            DailyStats = null,
        };
        StatisticsManager.NormalizeServerStatItem(legacyRecent, today);
        await legacyRecent.TodayUp.Should().BeEqualTo(0);
        await legacyRecent.TodayDown.Should().BeEqualTo(0);
        await legacyRecent.DateNow.Should().BeEqualTo(today.Ticks);
        await legacyRecent.Last30DaysUp.Should().BeEqualTo(400);
        await legacyRecent.Last30DaysDown.Should().BeEqualTo(800);
        await legacyRecent.DailyStats.Should().BeEqualTo($"{fiveDaysAgo:yyyyMMdd}:400:800");

        // Case 3: legacy row from 45 days ago (outside 30-day window)
        var expiredDay = today.AddDays(-45);
        var legacyExpired = new ServerStatItem
        {
            IndexId = "legacy-expired",
            DateNow = expiredDay.Ticks,
            TodayUp = 500,
            TodayDown = 900,
            TotalUp = 1500,
            TotalDown = 2900,
            DailyStats = null,
        };
        StatisticsManager.NormalizeServerStatItem(legacyExpired, today);
        await legacyExpired.TodayUp.Should().BeEqualTo(0);
        await legacyExpired.TodayDown.Should().BeEqualTo(0);
        await legacyExpired.DateNow.Should().BeEqualTo(today.Ticks);
        await legacyExpired.Last30DaysUp.Should().BeEqualTo(0);
        await legacyExpired.Last30DaysDown.Should().BeEqualTo(0);
        await legacyExpired.DailyStats.Should().BeEqualTo(string.Empty);
    }

    [Test]
    public async Task CloneServerStatItem_ShouldCopyDailyStatsAndLast30DaysTotals()
    {
        TestDatabase.Initialize();
        var config = CoreConfigTestFactory.CreateConfig(ECoreType.Xray);
        config.GuiItem.EnableStatistics = true;
        config.GuiItem.DisplayRealTimeSpeed = false;
        CoreConfigTestFactory.BindAppManagerConfig(config);

        var manager = StatisticsManager.Instance;
        var originalNow = manager.NowFunc;
        var today = new DateTime(2026, 6, 15);
        var yesterday = today.AddDays(-1);
        manager.NowFunc = () => today;

        var prefix = Guid.NewGuid().ToString("N");
        var srcProfile = new ProfileItem { IndexId = $"{prefix}-src", ConfigType = EConfigType.VLESS, Remarks = "src", Address = "example.test", Port = 443 };
        var dstProfile = new ProfileItem { IndexId = $"{prefix}-dst", ConfigType = EConfigType.VLESS, Remarks = "dst", Address = "example.test", Port = 443 };
        var dailyHistory = $"{yesterday:yyyyMMdd}:123:456";
        var srcStat = new ServerStatItem
        {
            IndexId = srcProfile.IndexId,
            DateNow = today.Ticks,
            TodayUp = 50,
            TodayDown = 75,
            Last30DaysUp = 173,
            Last30DaysDown = 531,
            TotalUp = 1000,
            TotalDown = 2000,
            DailyStats = dailyHistory,
        };

        await SQLiteHelper.Instance.InsertAllAsync([srcProfile, dstProfile]);
        await SQLiteHelper.Instance.ReplaceAsync(srcStat);
        try
        {
            await manager.Init(config, static _ => Task.CompletedTask);
            await manager.CloneServerStatItem(srcProfile.IndexId, dstProfile.IndexId);

            var clonedInMemory = manager.ServerStat.FirstOrDefault(t => t.IndexId == dstProfile.IndexId);
            await clonedInMemory.Should().NotBeNull();
            await clonedInMemory!.Last30DaysUp.Should().BeEqualTo(173);
            await clonedInMemory.Last30DaysDown.Should().BeEqualTo(531);
            await clonedInMemory.DailyStats.Should().BeEqualTo(dailyHistory);

            var clonedInDb = await SQLiteHelper.Instance.TableAsync<ServerStatItem>()
                .FirstOrDefaultAsync(t => t.IndexId == dstProfile.IndexId);
            await clonedInDb.Should().NotBeNull();
            await clonedInDb!.Last30DaysUp.Should().BeEqualTo(173);
            await clonedInDb.Last30DaysDown.Should().BeEqualTo(531);
            await clonedInDb.DailyStats.Should().BeEqualTo(dailyHistory);
        }
        finally
        {
            manager.Close();
            manager.NowFunc = originalNow;
            await SQLiteHelper.Instance.DeleteAsync(new ServerStatItem { IndexId = srcProfile.IndexId });
            await SQLiteHelper.Instance.DeleteAsync(new ServerStatItem { IndexId = dstProfile.IndexId });
            await SQLiteHelper.Instance.DeleteAsync(srcProfile);
            await SQLiteHelper.Instance.DeleteAsync(dstProfile);
        }
    }

    [Test]
    public async Task MidnightRollover_ShouldRollOverAllNodesAndPersistViaSaveTo()
    {
        TestDatabase.Initialize();
        var config = CoreConfigTestFactory.CreateConfig(ECoreType.Xray);
        config.GuiItem.EnableStatistics = true;
        config.GuiItem.DisplayRealTimeSpeed = false;
        CoreConfigTestFactory.BindAppManagerConfig(config);

        var manager = StatisticsManager.Instance;
        var originalNow = manager.NowFunc;
        var day1 = new DateTime(2026, 6, 15, 23, 59, 0);
        var day2 = new DateTime(2026, 6, 16, 0, 1, 0);
        manager.NowFunc = () => day1;

        var prefix = Guid.NewGuid().ToString("N");
        var activeProfile = new ProfileItem { IndexId = $"{prefix}-active", ConfigType = EConfigType.VLESS, Remarks = "active", Address = "example.test", Port = 443 };
        var inactiveProfile = new ProfileItem { IndexId = $"{prefix}-inactive", ConfigType = EConfigType.VLESS, Remarks = "inactive", Address = "example.test", Port = 443 };
        var activeStat = new ServerStatItem
        {
            IndexId = activeProfile.IndexId,
            DateNow = day1.Date.Ticks,
            TodayUp = 100,
            TodayDown = 200,
            TotalUp = 100,
            TotalDown = 200,
            DailyStats = string.Empty,
        };
        var inactiveStat = new ServerStatItem
        {
            IndexId = inactiveProfile.IndexId,
            DateNow = day1.Date.Ticks,
            TodayUp = 300,
            TodayDown = 400,
            TotalUp = 300,
            TotalDown = 400,
            DailyStats = string.Empty,
        };

        await SQLiteHelper.Instance.InsertAllAsync([activeProfile, inactiveProfile]);
        await SQLiteHelper.Instance.ReplaceAsync(activeStat);
        await SQLiteHelper.Instance.ReplaceAsync(inactiveStat);
        try
        {
            await manager.Init(config, static _ => Task.CompletedTask);

            // Advance past midnight
            manager.NowFunc = () => day2;

            var statsAfterMidnight = manager.ServerStat;
            var activeAfter = statsAfterMidnight.First(t => t.IndexId == activeProfile.IndexId);
            var inactiveAfter = statsAfterMidnight.First(t => t.IndexId == inactiveProfile.IndexId);

            await activeAfter.TodayUp.Should().BeEqualTo(0);
            await activeAfter.TodayDown.Should().BeEqualTo(0);
            await activeAfter.Last30DaysUp.Should().BeEqualTo(100);
            await activeAfter.Last30DaysDown.Should().BeEqualTo(200);
            await activeAfter.DailyStats.Should().BeEqualTo($"{day1:yyyyMMdd}:100:200");

            await inactiveAfter.TodayUp.Should().BeEqualTo(0);
            await inactiveAfter.TodayDown.Should().BeEqualTo(0);
            await inactiveAfter.Last30DaysUp.Should().BeEqualTo(300);
            await inactiveAfter.Last30DaysDown.Should().BeEqualTo(400);
            await inactiveAfter.DailyStats.Should().BeEqualTo($"{day1:yyyyMMdd}:300:400");

            await manager.SaveTo();

            var reloadedInactive = await SQLiteHelper.Instance.TableAsync<ServerStatItem>()
                .FirstAsync(t => t.IndexId == inactiveProfile.IndexId);
            await reloadedInactive.DateNow.Should().BeEqualTo(day2.Date.Ticks);
            await reloadedInactive.TodayUp.Should().BeEqualTo(0);
            await reloadedInactive.TodayDown.Should().BeEqualTo(0);
            await reloadedInactive.Last30DaysUp.Should().BeEqualTo(300);
            await reloadedInactive.Last30DaysDown.Should().BeEqualTo(400);
            await reloadedInactive.DailyStats.Should().BeEqualTo($"{day1:yyyyMMdd}:300:400");
        }
        finally
        {
            manager.Close();
            manager.NowFunc = originalNow;
            await SQLiteHelper.Instance.DeleteAsync(new ServerStatItem { IndexId = activeProfile.IndexId });
            await SQLiteHelper.Instance.DeleteAsync(new ServerStatItem { IndexId = inactiveProfile.IndexId });
            await SQLiteHelper.Instance.DeleteAsync(activeProfile);
            await SQLiteHelper.Instance.DeleteAsync(inactiveProfile);
        }
    }
}
