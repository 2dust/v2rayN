using ServiceLib.Tests.CoreConfig;

namespace ServiceLib.Tests.Handler;

public class TunLaunchTests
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
    public async Task MihomoTun_UsesNormalizedExclusionsFromLaunchSnapshot()
    {
        var config = CoreConfigTestFactory.CreateConfigWithTun(ECoreType.mihomo, false);
        config.TunModeItem.RouteExcludeAddress = ["192.0.2.7", "2001:db8::7"];
        CoreConfigTestFactory.BindAppManagerConfig(config);
        var routing = await CreateRoutingAsync();
        var source = Path.GetTempFileName();
        var output = Path.GetTempFileName();
        try
        {
            await File.WriteAllTextAsync(source, "mode: rule");
            var node = new ProfileItem { ConfigType = EConfigType.Custom, CoreType = ECoreType.mihomo, Address = source };
            var result = await CoreConfigContextBuilder.BuildAll(config, node);
            await result.Success.Should().BeTrue();
            var generated = await CoreConfigHandler.GenerateClientConfig(result.MainResult.Context, output);
            await generated.Success.Should().BeTrue();
            var excluded = YamlUtils.FromYaml(await File.ReadAllTextAsync(output))["tun"]["route-exclude-address"];
            await excluded[0].ToString().Should().BeEqualTo("192.0.2.7/32");
            await excluded[1].ToString().Should().BeEqualTo("2001:db8::7/128");
        }
        finally
        {
            File.Delete(source);
            File.Delete(output);
            await ConfigDbHandler.RemoveRoutingItem(routing);
        }
    }

    [Test]
    [NotInParallel]
    public async Task BuildAll_TunUsesSnapshotForBothCoresAndNormalizesHostExclusions()
    {
        var config = CoreConfigTestFactory.CreateConfigWithTun(ECoreType.Xray, false);
        config.Inbound[0].LocalPort = 12345;
        config.TunModeItem.EnableLegacyProtect = true;
        config.TunModeItem.RouteExcludeAddress = ["192.0.2.7", "2001:db8::7"];
        CoreConfigTestFactory.BindAppManagerConfig(CoreConfigTestFactory.CreateConfig());
        var routing = await CreateRoutingAsync();
        try
        {
            var node = CoreConfigTestFactory.CreateVmessNode(ECoreType.Xray, "");
            var result = await CoreConfigContextBuilder.BuildAll(config, node);
            await result.Success.Should().BeTrue();
            var helper = result.PreSocksResult!.Context;
            await helper.Node.Port.Should().BeEqualTo(12345);
            await helper.AppConfig.TunModeItem.RouteExcludeAddress!.Should()
                .BeEquivalentTo(new[] { "192.0.2.7/32", "2001:db8::7/128" }, StringComparer.Ordinal);
            var generated = await CoreConfigHandler.GenerateClientConfig(helper, null);
            var inbounds = JsonNode.Parse(generated.Data!.ToString()!)!["inbounds"]!.AsArray();
            await inbounds.Any(i => i!["type"]?.ToString() == "mixed").Should().BeFalse();
        }
        finally
        {
            await ConfigDbHandler.RemoveRoutingItem(routing);
        }
    }

    private static async Task<YamlDotNet.RepresentationModel.YamlMappingNode> GenerateMihomo(
        Config config, string profile)
    {
        CoreConfigTestFactory.BindAppManagerConfig(config);
        var source = Path.GetTempFileName();
        var output = Path.GetTempFileName();
        try
        {
            await File.WriteAllTextAsync(source, profile);
            var node = new ProfileItem { ConfigType = EConfigType.Custom, CoreType = ECoreType.mihomo, Address = source };
            var context = CoreConfigTestFactory.CreateContext(config, node, ECoreType.mihomo);
            await (await CoreConfigHandler.GenerateClientConfig(context, output)).Success.Should().BeTrue();
            return YamlUtils.FromYaml(await File.ReadAllTextAsync(output));
        }
        finally
        {
            File.Delete(source);
            File.Delete(output);
        }
    }

    [Test]
    [NotInParallel]
    public async Task MihomoTun_AppliesRoutingSettingsAndInterceptsTcpDns()
    {
        var config = CoreConfigTestFactory.CreateConfigWithTun(ECoreType.mihomo, false);
        config.TunModeItem.AutoRoute = true;
        config.TunModeItem.StrictRoute = true;
        config.TunModeItem.RouteExcludeAddress = ["192.0.2.0/24"];
        var tun = (await GenerateMihomo(config, "mode: rule"))["tun"];
        await tun["strict-route"].ToString().Should().BeEqualTo("true");
        await tun["route-exclude-address"][0].ToString().Should().BeEqualTo("192.0.2.0/24");
        if (OperatingSystem.IsMacOS())
        {
            await tun["dns-mode"].ToString().Should().BeEqualTo("hijack");
        }
        await tun["dns-hijack"][1].ToString().Should().BeEqualTo("tcp://any:53");
    }
}
