using ServiceLib.Tests.CoreConfig;

namespace ServiceLib.Tests.Handler;

public class ConfigHandlerCustomSubscriptionTests
{
    private const string MuxUuid = "00000000-0000-0000-0000-000000000001";

    private const string FullXrayConfigs = """
        [
          {"remarks":"custom-1","inbounds":[{"tag":"socks","listen":"127.0.0.1","port":10808,"protocol":"socks","settings":{"auth":"noauth","udp":true}}],"outbounds":[{"tag":"proxy","protocol":"vless","settings":{"vnext":[{"address":"127.0.0.1","port":443,"users":[{"id":"00000000-0000-0000-0000-000000000001","encryption":"none"}]}]},"streamSettings":{"network":"tcp"}}],"routing":{"domainStrategy":"AsIs","rules":[]}},
          {"remarks":"custom-2","inbounds":[{"tag":"socks","listen":"127.0.0.1","port":10808,"protocol":"socks","settings":{"auth":"noauth","udp":true}}],"outbounds":[{"tag":"proxy","protocol":"vless","settings":{"vnext":[{"address":"127.0.0.1","port":443,"users":[{"id":"00000000-0000-0000-0000-000000000001","encryption":"none"}]}]},"streamSettings":{"network":"tcp"}}],"routing":{"domainStrategy":"AsIs","rules":[]}}
        ]
        """;

    [Test]
    public async Task AddBatchServers_FullConfigsFromSubscription_InheritSubscriptionPreSocksPort()
    {
        var config = CoreConfigTestFactory.CreateConfig();
        CoreConfigTestFactory.BindAppManagerConfig(config);
        TestDatabase.Initialize();

        var subId = $"sub-{Guid.NewGuid():N}";
        await SQLiteHelper.Instance.ReplaceAsync(new SubItem
        {
            Id = subId,
            Remarks = "sub",
            Url = "http://127.0.0.1/sub",
            PreSocksPort = 10808,
        });
        var oldProfile = CoreConfigTestFactory.CreateVmessNode(ECoreType.Xray, $"profile-{Guid.NewGuid():N}", "old");
        oldProfile.Subid = subId;
        oldProfile.IsSub = true;
        await SQLiteHelper.Instance.InsertAsync(oldProfile);

        var count = await ConfigDbHandler.AddBatchServers(FullXrayConfigs, subId, true);
        var profiles = await ConfigDbQuery.ProfileItems(subId) ?? [];

        await count.Should().BeEqualTo(2);
        await profiles.Should().HaveCount(2);
        await profiles.Any(profile => profile.IndexId == oldProfile.IndexId).Should().BeFalse();
        foreach (var profile in profiles)
        {
            await profile.ConfigType.Should().BeEqualTo(EConfigType.Custom);
            await profile.PreSocksPort.Should().BeEqualTo(10808);
        }
    }

    [Test]
    public async Task AddBatchServers_UnsuccessfulSubscriptionUpdate_PreservesExistingProfiles()
    {
        var config = CoreConfigTestFactory.CreateConfig();
        CoreConfigTestFactory.BindAppManagerConfig(config);
        TestDatabase.Initialize();

        var subId = $"sub-failed-{Guid.NewGuid():N}";
        await SQLiteHelper.Instance.ReplaceAsync(new SubItem
        {
            Id = subId,
            Remarks = "sub",
            Url = "http://127.0.0.1/sub",
        });

        var existing = CoreConfigTestFactory.CreateVmessNode(ECoreType.Xray, $"profile-{Guid.NewGuid():N}", "existing");
        existing.Subid = subId;
        existing.IsSub = true;
        await SQLiteHelper.Instance.InsertAsync(existing);

        var invalidSubscription = Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes("not a valid profile"));
        var count = await ConfigDbHandler.AddBatchServers(invalidSubscription, subId, true);
        var profiles = await ConfigDbQuery.ProfileItems(subId) ?? [];

        await (count < 1).Should().BeTrue();
        await profiles.Should().HaveCount(1);
        await profiles[0].IndexId.Should().BeEqualTo(existing.IndexId);
    }

    [Test]
    [Arguments("example.com", true)]
    [Arguments("other.example.com", false)]
    public async Task AddBatchServers_SubscriptionRefresh_OnlyPreservesMuxForMatchingNodes(
        string refreshedHost, bool shouldPreserve)
    {
        var config = CoreConfigTestFactory.CreateConfig();
        CoreConfigTestFactory.BindAppManagerConfig(config);
        TestDatabase.Initialize();

        var subId = $"sub-mux-{Guid.NewGuid():N}";
        await SQLiteHelper.Instance.ReplaceAsync(new SubItem
        {
            Id = subId,
            Remarks = "sub",
            Url = "http://127.0.0.1/sub",
        });
        static string Link(string host) => $"vless://{MuxUuid}@{host}:443?encryption=none&type=tcp#mux-node";
        await ConfigDbHandler.AddBatchServers(Link("example.com"), subId, true);
        var existing = (await ConfigDbQuery.ProfileItems(subId))!.Single();
        existing.SetMuxExtra(new MuxExtraItem
        {
            Xray = new() { Enabled = true, MaxInnerConns = 4 },
            SingBox = new() { Enabled = false, Protocol = "smux" },
        });
        await SQLiteHelper.Instance.UpdateAsync(existing);

        var count = await ConfigDbHandler.AddBatchServers(Link(refreshedHost), subId, true);
        var profiles = await ConfigDbQuery.ProfileItems(subId) ?? [];

        await count.Should().BeEqualTo(1);
        await profiles.Should().HaveCount(1);
        if (shouldPreserve)
        {
            await profiles[0].MuxExtra.Should().BeEqualTo(existing.MuxExtra);
        }
        else
        {
            await string.IsNullOrEmpty(profiles[0].MuxExtra).Should().BeTrue();
        }
    }

    [Test]
    [NotInParallel]
    [Arguments("node-clone", "renamed", "node-clone", "first,node-clone,renamed")]
    [Arguments("node", "node", "node", "first,node,node-clone")]
    [Arguments("node", null, "node-clone", "first,node-clone")]
    public async Task AddBatchServers_SubscriptionRefresh_KeepsClonesAndActiveServer(string active, string? newName, string expected, string servers)
    {
        var (config, subId) = await InitSubscription();
        const string first = $"vless://{MuxUuid}@first.example.com:443?encryption=none&type=tcp#first\n";
        await ConfigDbHandler.AddBatchServers($"{first}vless://{MuxUuid}@example.com:443?encryption=none&type=tcp#node", subId, true);
        var original = (await ConfigDbQuery.ProfileItems(subId))!.Single(profile => profile.Remarks == "node");

        await ConfigDbHandler.CopyServer([original]);
        config.IndexId = (await ConfigDbQuery.ProfileItems(subId))!.Single(profile => profile.Remarks == active).IndexId;
        var update = newName is null ? first : $"{first}vless://{MuxUuid}@example.com:8443?encryption=none&type=tcp#{newName}";
        await ConfigDbHandler.AddBatchServers(update, subId, true);
        var profiles = await ConfigDbQuery.ProfileItems(subId) ?? [];

        await string.Join(",", profiles.Select(profile => profile.Remarks).Order()).Should().BeEqualTo(servers);
        await profiles.Single(profile => profile.IndexId == config.IndexId).Remarks.Should().BeEqualTo(expected);
    }

    [Test]
    [NotInParallel]
    public async Task AddBatchServers_SubscriptionRefresh_KeepsStatisticsOfEqualClones()
    {
        var (_, subId) = await InitSubscription();
        SQLiteHelper.Instance.CreateTable<ServerStatItem>();
        await StatisticsManager.Instance.ClearAllServerStatistics();
        var statistics = StatisticsManager.Instance.ServerStat;
        const string link = $"vless://{MuxUuid}@example.com:443?encryption=none&type=tcp#node";
        await ConfigDbHandler.AddBatchServers(link, subId, true);
        var original = (await ConfigDbQuery.ProfileItems(subId))!.Single();
        await ConfigDbHandler.CopyServer([original, original]);
        var clones = (await ConfigDbQuery.ProfileItems(subId))!.Where(profile => !profile.IsSub).ToList();
        statistics.Add(new() { IndexId = original.IndexId, TotalUp = 100 });
        statistics.Add(new() { IndexId = clones[0].IndexId, TotalUp = 1 });
        statistics.Add(new() { IndexId = clones[1].IndexId, TotalUp = 2 });

        await ConfigDbHandler.AddBatchServers(link, subId, true);
        await ConfigDbHandler.AddBatchServers(link.Replace("#node", "#renamed"), subId, true);
        var refreshed = (await ConfigDbQuery.ProfileItems(subId))!.Single(profile => profile.IsSub);

        long[] Traffic(string indexId) => statistics.Where(stat => stat.IndexId == indexId).Select(stat => stat.TotalUp).ToArray();
        await string.Join(",", Traffic(refreshed.IndexId)).Should().BeEqualTo("100");
        await string.Join(",", Traffic(clones[0].IndexId)).Should().BeEqualTo("1");
        await string.Join(",", Traffic(clones[1].IndexId)).Should().BeEqualTo("2");
    }

    [Test]
    [Arguments(EConfigType.Custom)]
    [Arguments(EConfigType.Outbound)]
    public async Task AddBatchServers_SubscriptionRefresh_KeepsClonedConfigFile(EConfigType configType)
    {
        var (_, subId) = await InitSubscription();
        await ConfigDbHandler.AddBatchServers(FullXrayConfigs, subId, true);
        var original = (await ConfigDbQuery.ProfileItems(subId))!.Single(profile => profile.Remarks == "custom-1");
        original.ConfigType = configType;
        await SQLiteHelper.Instance.UpdateAsync(original);

        await ConfigDbHandler.CopyServer([original]);
        await ConfigDbHandler.AddBatchServers(FullXrayConfigs, subId, true);
        var profiles = await ConfigDbQuery.ProfileItems(subId) ?? [];

        await profiles.Should().HaveCount(3);
        var clone = profiles.Single(profile => profile.Remarks == "custom-1-clone");
        await clone.ConfigType.Should().BeEqualTo(configType);
        await File.Exists(Utils.GetConfigPath(clone.Address)).Should().BeTrue();
        await File.Exists(Utils.GetConfigPath(original.Address)).Should().BeFalse();
    }

    private static async Task<(Config Config, string SubId)> InitSubscription()
    {
        var config = CoreConfigTestFactory.CreateConfig();
        CoreConfigTestFactory.BindAppManagerConfig(config);
        TestDatabase.Initialize();

        var subId = $"sub-clone-{Guid.NewGuid():N}";
        await SQLiteHelper.Instance.ReplaceAsync(new SubItem { Id = subId, Remarks = "sub", Url = "http://127.0.0.1/sub" });
        return (config, subId);
    }
}
