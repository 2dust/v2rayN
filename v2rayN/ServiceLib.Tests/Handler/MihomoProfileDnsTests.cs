using ServiceLib.Tests.CoreConfig;

namespace ServiceLib.Tests.Handler;

public class MihomoProfileDnsTests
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
    public async Task MihomoTun_DoesNotHijackQueriesWhenProfileDisablesDns()
    {
        var config = CoreConfigTestFactory.CreateConfigWithTun(ECoreType.mihomo, false);
        config.ClashUIItem.EnableIPv6 = false;
        var generated = await GenerateMihomo(config, "ipv6: true\ndns: {enable: false}\nrules: ['MATCH,DIRECT']");
        await generated["ipv6"].ToString().Should().BeEqualTo("true");
        var tun = generated["tun"];
        await tun["dns-mode"].ToString().Should().BeEqualTo("disabled");
        await (tun["dns-hijack"] is YamlDotNet.RepresentationModel.YamlSequenceNode { Children.Count: 0 }).Should().BeTrue();
    }

    [Test]
    [NotInParallel]
    [Arguments(true, null)]
    [Arguments(false, null)]
    [Arguments(true, "127.0.0.1:15353")]
    [Arguments(false, "0.0.0.0:15353")]
    [Arguments(true, "[::1]:15353")]
    [Arguments(true, "192.0.2.4:53")]
    [Arguments(true, "invalid")]
    public async Task CustomDns_MihomoHelperUsesOnlyTheLocalProfileResolver(bool singbox, string? listen)
    {
        var config = CoreConfigTestFactory.CreateConfig(ECoreType.mihomo);
        config.CoreTypeItem.Add(new() { ConfigType = EConfigType.Custom, CoreType = singbox ? ECoreType.sing_box : ECoreType.Xray });
        config.SimpleDNSItem.RemoteDNS = "https://app.example/dns-query";
        CoreConfigTestFactory.BindAppManagerConfig(config);
        var routing = await CreateRoutingAsync();
        var source = Path.GetTempFileName();
        var output = Path.GetTempFileName();
        try
        {
            var profile = "socks-port: 10809\nmode: global\nrules: [\"MATCH,REJECT\"]\ndns:\n  enable: true\n  nameserver: [192.0.2.20]\n"
                + "  nameserver-policy: {example.org: [192.0.2.21, 'https://192.0.2.22/dns-query'], example.net: 192.0.2.23}\n";
            if (listen != null)
            {
                profile += $"  listen: \"{listen}\"\n";
            }
            await File.WriteAllTextAsync(source, profile);
            var node = new ProfileItem { ConfigType = EConfigType.Custom, CoreType = ECoreType.mihomo, Address = source, PreSocksPort = 10809 };
            var result = await CoreConfigContextBuilder.BuildAll(config, node);
            if (listen is "invalid" or "192.0.2.4:53")
            {
                await result.Success.Should().BeFalse();
                return;
            }

            await result.Success.Should().BeTrue();
            await result.PreSocksResult!.Context.RunCoreType.Should().BeEqualTo(singbox ? ECoreType.sing_box : ECoreType.Xray);
            await (await File.ReadAllTextAsync(source)).Should().BeEqualTo(profile);
            File.Delete(source);
            var main = await CoreConfigHandler.GenerateClientConfig(result.MainResult.Context, output);
            await main.Success.Should().BeTrue();
            var dns = YamlUtils.FromYaml(await File.ReadAllTextAsync(output))["dns"];
            await dns["nameserver"][0].ToString().Should().BeEqualTo("192.0.2.20");
            await dns["nameserver-policy"]["example.net"].ToString().Should().BeEqualTo("192.0.2.23");
            var endpoint = IPEndPoint.Parse(dns["listen"].ToString());
            await (endpoint.Port > 0).Should().BeTrue();
            if (listen != null)
            {
                await endpoint.ToString().Should().BeEqualTo(listen);
            }
            else
            {
                await endpoint.Address.Equals(IPAddress.Loopback).Should().BeTrue();
            }

            var helper = result.PreSocksResult!.Context with { CoreVersion = new SemanticVersion(26, 12, 22) };
            var generated = await CoreConfigHandler.GenerateClientConfig(helper, null);
            await generated.Success.Should().BeTrue();
            var json = JsonNode.Parse(generated.Data!.ToString()!)!;
            var servers = json["dns"]!["servers"]!.AsArray();
            await servers.Count.Should().BeEqualTo(1);
            var address = endpoint.Address.Equals(IPAddress.Any) ? IPAddress.Loopback : endpoint.Address;
            if (singbox)
            {
                await servers[0]!["server"]!.ToString().Should().BeEqualTo(address.ToString());
                await servers[0]!["server_port"]!.GetValue<int>().Should().BeEqualTo(endpoint.Port);
                await (servers[0]!["detour"] == null).Should().BeTrue();
                await json["route"]!["default_domain_resolver"]!["server"]!.ToString().Should().BeEqualTo(Global.SingboxRemoteDNSTag);
            }
            else
            {
                await servers[0]!.ToString().Should().BeEqualTo($"tcp+local://{new IPEndPoint(address, endpoint.Port)}");
                await json["outbounds"]!.AsArray().Any(o => o!["protocol"]!.ToString() == "dns").Should().BeFalse();
            }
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
    [Arguments(ECoreType.Xray)]
    [Arguments(ECoreType.sing_box)]
    public async Task Helper_RedirectsClientDnsToMihomoBeforeTemplateRules(ECoreType core)
    {
        var config = CoreConfigTestFactory.CreateConfig(ECoreType.mihomo);
        config.CoreTypeItem.Add(new() { ConfigType = EConfigType.Custom, CoreType = core });
        CoreConfigTestFactory.BindAppManagerConfig(config);
        var routing = await CreateRoutingAsync();
        var source = Path.GetTempFileName();
        try
        {
            await File.WriteAllTextAsync(source, "dns: {enable: true, listen: '127.0.0.1:15353', nameserver: [192.0.2.4]}");
            var node = new ProfileItem { ConfigType = EConfigType.Custom, CoreType = ECoreType.mihomo, Address = source, PreSocksPort = 10809 };
            var result = await CoreConfigContextBuilder.BuildAll(config, node);
            await result.Success.Should().BeTrue();
            var template = core == ECoreType.sing_box
                ? """{"route":{"rules":[{"port":53,"outbound":"proxy"}]}}"""
                : """
                {
                  "outbounds": [{"tag":"v2rayn-mihomo-dns","protocol":"blackhole"}],
                  "routing": {"rules":[{"type":"field","port":"53","outboundTag":"proxy"}]}
                }
                """;
            var context = result.PreSocksResult!.Context with { FullConfigTemplate = new() { Enabled = true, Config = template } };
            var generated = await CoreConfigHandler.GenerateClientConfig(context, null);
            await generated.Success.Should().BeTrue();
            var helper = JsonNode.Parse(generated.Data!.ToString()!)!;
            if (core == ECoreType.sing_box)
            {
                var first = helper["route"]!["rules"]![0]!;
                await (first["action"]?.ToString()).Should().BeEqualTo("hijack-dns");
                await first["port"]!.ToString().Should().BeEqualTo("53");
                return;
            }

            var rules = helper["routing"]!["rules"]!.AsArray();
            await (rules[0]!["port"]?.ToString()).Should().BeEqualTo("53");
            var target = rules[0]!["outboundTag"]!.ToString();
            var outbounds = helper["outbounds"]!.AsArray();
            var redirect = outbounds.Single(o => o!["tag"]!.ToString() == target)!;
            await redirect["protocol"]!.ToString().Should().BeEqualTo("freedom");
            await redirect["settings"]!["redirect"]!.ToString().Should().BeEqualTo("127.0.0.1:15353");
            await outbounds.Any(o => o!["tag"]!.ToString() == "v2rayn-mihomo-dns" && o["protocol"]!.ToString() == "blackhole").Should().BeTrue();
            await rules.Last()!["outboundTag"]!.ToString().Should().BeEqualTo("proxy");
        }
        finally
        {
            File.Delete(source);
            await ConfigDbHandler.RemoveRoutingItem(routing);
        }
    }

    [Test]
    [NotInParallel]
    [Arguments(true, true)]
    [Arguments(false, true)]
    [Arguments(true, false)]
    [Arguments(false, false)]
    public async Task CustomDns_MihomoHelperDistinguishesDisabledFromAbsent(bool singbox, bool disabled)
    {
        var config = CoreConfigTestFactory.CreateConfig(ECoreType.mihomo);
        config.CoreTypeItem.Add(new() { ConfigType = EConfigType.Custom, CoreType = singbox ? ECoreType.sing_box : ECoreType.Xray });
        config.SimpleDNSItem.RemoteDNS = "https://app.example/dns-query";
        CoreConfigTestFactory.BindAppManagerConfig(config);
        var routing = await CreateRoutingAsync();
        var source = Path.GetTempFileName();
        try
        {
            await File.WriteAllTextAsync(source, "socks-port: 10809\nrules: [\"MATCH,REJECT\"]\n" + (disabled ? "dns: {enable: false}\n" : ""));
            var node = new ProfileItem { ConfigType = EConfigType.Custom, CoreType = ECoreType.mihomo, Address = source, PreSocksPort = 10809 };
            var result = await CoreConfigContextBuilder.BuildAll(config, node);
            await result.Success.Should().BeTrue();
            await result.PreSocksResult!.Context.RunCoreType.Should().BeEqualTo(singbox ? ECoreType.sing_box : ECoreType.Xray);
            var generated = await CoreConfigHandler.GenerateClientConfig(result.PreSocksResult!.Context, null);
            await generated.Success.Should().BeTrue();
            var json = JsonNode.Parse(generated.Data!.ToString()!)!;
            if (disabled)
            {
                await (json["dns"] == null).Should().BeTrue();
                var rule = json[singbox ? "route" : "routing"]!["rules"]!.AsArray()
                    .OfType<JsonObject>().First(r => r["process_path"] == null && r["process"] == null);
                await rule["port"]!.ToString().Should().BeEqualTo("53");
                await rule[singbox ? "outbound" : "outboundTag"]!.ToString().Should().BeEqualTo(Global.ProxyTag);
            }
            else
            {
                await json["dns"]!.ToString().Should().Contain("app.example");
            }
        }
        finally
        {
            File.Delete(source);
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
}
