namespace ServiceLib.Tests.CoreConfig.Singbox;

public class CoreConfigSingboxStatisticTests : CoreConfigSingboxServiceTestsBase
{
    [Test]
    [NotInParallel]
    [Arguments(true, true)]
    [Arguments(true, false)]
    [Arguments(false, true)]
    [Arguments(false, false)]
    public async Task Experimental_AvoidsMihomoControllerAndCacheConflicts(bool behindMihomo, bool cacheEnabled)
    {
        var config = CoreConfigTestFactory.CreateConfigWithTun(ECoreType.sing_box, false);
        config.CoreBasicItem.EnableCacheFile4Sbox = cacheEnabled;
        config.SimpleDNSItem.FakeIP = true;
        CoreConfigTestFactory.BindAppManagerConfig(config);
        var node = CoreConfigTestFactory.CreateSocksNode(ECoreType.sing_box);
        var context = CoreConfigTestFactory.CreateContext(config, node, ECoreType.sing_box);
        context.ProtectCoreTypeList.Add(behindMihomo ? ECoreType.mihomo : ECoreType.Xray);

        var experimental = GenerateConfig(context).experimental;
        var expectedController = behindMihomo ? null : $"{Global.Loopback}:{AppManager.Instance.StatePort2}";
        await (experimental?.clash_api?.external_controller).Should().BeEqualTo(expectedController);
        var cache = experimental?.cache_file;
        if (!cacheEnabled)
        {
            await cache.Should().BeNull();
            return;
        }

        await cache!.enabled.Should().BeTrue();
        await cache.store_fakeip.Should().BeEqualTo(true);
        await cache.path.Should().BeEqualTo(Utils.GetBinPath(behindMihomo ? "sing-box-cache.db" : "cache.db"));
    }
}
