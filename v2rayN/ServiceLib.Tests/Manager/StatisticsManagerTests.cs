using ServiceLib.Tests.CoreConfig;

namespace ServiceLib.Tests.Manager;

[NotInParallel]
public class StatisticsManagerTests
{
    private const string ActiveId = "5100000000000000001";
    private const string RoutedId = "-5100000000000000002";
    private const string RoutedGroupId = "5100000000000000003";

    [Test]
    public async Task XrayTraffic_RoutedToSpecificNodes_ShouldBeCreditedToThoseNodes()
    {
        var manager = new StatisticsManager();

        var updates = await RunAsync(manager,
        [
            new()
            {
                ["proxy"] = (1, 10),
                ["direct"] = (2, 20),
                [$"{RoutedId}-proxy-Node-B"] = (3, 300),
                [$"{RoutedGroupId}-proxy-Group-1-Node-C"] = (4, 400),
                [$"{RoutedGroupId}-proxy-Group-2-Node-D"] = (5, 500),
            },
            new()
            {
                ["proxy"] = (2, 30),
                ["direct"] = (2, 25),
                [$"{RoutedId}-proxy-Node-B"] = (10, 1000),
                [$"{RoutedGroupId}-proxy-Group-1-Node-C"] = (4, 400),
                [$"{RoutedGroupId}-proxy-Group-2-Node-D"] = (6, 600),
            },
        ]);

        await updates[0].IndexId.Should().BeEqualTo(ActiveId);
        await (updates[0].ProxyUp, updates[0].ProxyDown).Should().BeEqualTo((13L, 1210L));
        await (updates[0].DirectUp, updates[0].DirectDown).Should().BeEqualTo((2L, 20L));
        await (updates[1].ProxyUp, updates[1].ProxyDown).Should().BeEqualTo((9L, 820L));
        await (updates[1].TodayUp, updates[1].TodayDown).Should().BeEqualTo((2L, 30L));

        await AssertTraffic(manager, ActiveId, 2, 30);
        await AssertTraffic(manager, RoutedId, 10, 1000);
        await AssertTraffic(manager, RoutedGroupId, 10, 1000);
    }

    [Test]
    public async Task XrayTraffic_RoutedToActiveNode_ShouldBeAddedToItsProxyTraffic()
    {
        var manager = new StatisticsManager();

        var updates = await RunAsync(manager,
        [
            new()
            {
                ["proxy"] = (1, 10),
                [$"{ActiveId}-proxy-Node-A"] = (2, 200),
            },
        ]);

        await (updates[0].ProxyUp, updates[0].ProxyDown).Should().BeEqualTo((3L, 210L));
        await (updates[0].TodayUp, updates[0].TodayDown).Should().BeEqualTo((3L, 210L));
        await AssertTraffic(manager, ActiveId, 3, 210);
    }

    [Test]
    public async Task XrayTraffic_ThroughChainHops_ShouldNotBeCountedTwice()
    {
        var manager = new StatisticsManager();

        var updates = await RunAsync(manager,
        [
            new()
            {
                ["proxy"] = (1, 10),
                ["chain-proxy-1-Hop"] = (1, 10),
                [$"{RoutedId}-proxy-Chain"] = (2, 200),
                [$"chain-{RoutedId}-proxy-Chain-1-Hop"] = (2, 200),
            },
        ]);

        await (updates[0].ProxyUp, updates[0].ProxyDown).Should().BeEqualTo((3L, 210L));
        await AssertTraffic(manager, ActiveId, 1, 10);
        await AssertTraffic(manager, RoutedId, 2, 200);
        await manager.ServerStat.Count.Should().BeEqualTo(2);
    }

    [Test]
    public async Task XrayTraffic_AfterCoreRestart_ShouldNotLowerAnyNode()
    {
        var manager = new StatisticsManager();

        await RunAsync(manager,
        [
            new()
            {
                ["proxy"] = (1, 100),
                [$"{RoutedId}-proxy-Node-B"] = (2, 200),
            },
            // restarted, the routed node has already passed the previous total
            new()
            {
                ["proxy"] = (1, 10),
                [$"{RoutedId}-proxy-Node-B"] = (5, 5000),
            },
            new()
            {
                ["proxy"] = (1, 10),
                [$"{RoutedId}-proxy-Node-B"] = (5, 5000),
            },
            // restarted without the rule
            new() { ["proxy"] = (30, 6000), },
            new() { ["proxy"] = (30, 6000), },
        ]);

        await AssertTraffic(manager, ActiveId, 32, 6110);
        await AssertTraffic(manager, RoutedId, 7, 5200);
    }

    private static async Task AssertTraffic(StatisticsManager manager, string indexId, long up, long down)
    {
        var stat = manager.ServerStat.Single(t => t.IndexId == indexId);
        await (stat.TodayUp, stat.TodayDown).Should().BeEqualTo((up, down));
        await (stat.TotalUp, stat.TotalDown).Should().BeEqualTo((up, down));
    }

    // Serves each snapshot (outbound tag -> uplink/downlink in KB) once, as Xray does on /debug/vars
    private static async Task<List<ServerSpeedItem>> RunAsync(StatisticsManager manager,
        List<Dictionary<string, (long Up, long Down)>> snapshots)
    {
        TestDatabase.Initialize();
        var config = CoreConfigTestFactory.CreateConfig(ECoreType.Xray);
        config.IndexId = ActiveId;
        config.GuiItem.EnableStatistics = true;
        CoreConfigTestFactory.BindAppManagerConfig(config);
        var runningCoreType = AppManager.Instance.RunningCoreType;
        AppManager.Instance.RunningCoreType = ECoreType.Xray;

        using var listener = new HttpListener();
        listener.Prefixes.Add($"{Global.HttpProtocol}{Global.Loopback}:{AppManager.Instance.StatePort}/");
        listener.Start();

        var updates = new List<ServerSpeedItem>();
        var updated = new SemaphoreSlim(0);
        try
        {
            await manager.Init(config, update =>
            {
                updates.Add(update);
                updated.Release();
                return Task.CompletedTask;
            });

            foreach (var snapshot in snapshots)
            {
                var context = await listener.GetContextAsync().WaitAsync(TimeSpan.FromSeconds(10));
                var outbound = new JsonObject();
                foreach (var (tag, (up, down)) in snapshot)
                {
                    outbound[tag] = new JsonObject { ["uplink"] = up * 1024, ["downlink"] = down * 1024 };
                }
                var vars = new JsonObject { ["stats"] = new JsonObject { ["outbound"] = outbound } };
                context.Response.Close(Encoding.UTF8.GetBytes(vars.ToJsonString()), false);
                await (await updated.WaitAsync(TimeSpan.FromSeconds(10))).Should().BeTrue();
            }
            return updates;
        }
        finally
        {
            manager.Close();
            AppManager.Instance.RunningCoreType = runningCoreType;
            foreach (var indexId in new[] { ActiveId, RoutedId, RoutedGroupId })
            {
                await SQLiteHelper.Instance.DeleteAsync(new ServerStatItem { IndexId = indexId });
            }
        }
    }
}
