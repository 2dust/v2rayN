using ServiceLib.Tests.CoreConfig;

namespace ServiceLib.Tests.Handler;

public class MihomoListenerTests
{
    private static async Task<RoutingItem> CreateRoutingAsync()
    {
        TestDatabase.Initialize();
        SQLiteHelper.Instance.CreateTable<FullConfigTemplateItem>();
        SQLiteHelper.Instance.CreateTable<DNSItem>();
        SQLiteHelper.Instance.CreateTable<RoutingItem>();
        var routing = new RoutingItem { Id = Guid.NewGuid().ToString(), RuleSet = "[]", IsActive = true };
        await SQLiteHelper.Instance.InsertAsync(routing);
        return routing;
    }

    [Test]
    [NotInParallel]
    [Arguments(10808, 10808, 18080, false)]
    [Arguments(10809, 10808, 10809, false)]
    [Arguments(10809, 10809, 10808, false)]
    [Arguments(10809, 18081, 18080, false)]
    [Arguments(10809, 10808, 18080, true)]
    public async Task Mihomo_OnlyOneCoreBindsTheAppPort(int port, int socksPort, int httpPort, bool tun)
    {
        var config = CoreConfigTestFactory.CreateConfig(ECoreType.mihomo);
        config.TunModeItem.EnableTun = tun;
        config.Inbound.First().LocalPort = 10808;
        CoreConfigTestFactory.BindAppManagerConfig(config);
        var routing = await CreateRoutingAsync();
        var source = Path.GetTempFileName();
        var output = Path.GetTempFileName();
        try
        {
            await File.WriteAllTextAsync(source, $"mixed-port: 10808\nsocks-port: {socksPort}\nport: {httpPort}");
            var node = new ProfileItem { ConfigType = EConfigType.Custom, CoreType = ECoreType.mihomo, Address = source, PreSocksPort = port };
            var result = await CoreConfigContextBuilder.BuildAll(config, node);
            await result.Success.Should().BeTrue();
            await result.MainResult.Context.IsTunEnabled.Should().BeEqualTo(tun);
            var expectedPort = tun ? 10808 : port;
            await (result.PreSocksResult != null).Should().BeEqualTo(expectedPort != 10808);
            var main = await CoreConfigHandler.GenerateClientConfig(result.MainResult.Context, output);
            await main.Success.Should().BeTrue();
            var yaml = YamlUtils.FromYaml(await File.ReadAllTextAsync(output));
            var dedicated = socksPort == expectedPort && expectedPort != 10808;
            await yaml[dedicated ? "socks-port" : "mixed-port"].ToString().Should().BeEqualTo(expectedPort.ToString());
            await yaml.Children.ContainsKey("mixed-port").Should().BeEqualTo(!dedicated);
            await yaml.Children.ContainsKey("socks-port").Should().BeEqualTo(dedicated || socksPort == 18081);
            await yaml.Children.ContainsKey("port").Should().BeEqualTo(httpPort == 18080);
        }
        finally
        {
            File.Delete(source);
            File.Delete(output);
            await ConfigDbHandler.RemoveRoutingItem(routing);
        }
    }
}
