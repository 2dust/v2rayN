using ServiceLib.Tests.CoreConfig;

namespace ServiceLib.Tests.Handler;

public class CustomProfileDnsTests
{
    private const string Socks = """{"protocol":"socks","listen":"127.0.0.1","port":10808,"settings":{"auth":"noauth","udp":true}}""";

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
    [Arguments(ECoreType.Xray)]
    [Arguments(ECoreType.sing_box)]
    public async Task GenerateClientConfig_TunTemplateWithoutTun_ShouldFail(ECoreType core)
    {
        var config = CoreConfigTestFactory.CreateConfigWithTun(core, false);
        CoreConfigTestFactory.BindAppManagerConfig(config);
        var node = CoreConfigTestFactory.CreateVmessNode(core);
        var context = CoreConfigTestFactory.CreateContext(config, node, core) with
        {
            FullConfigTemplate = new() { Enabled = true, TunConfig = """{"inbounds":[],"outbounds":[]}""" },
        };

        var result = await CoreConfigHandler.GenerateClientConfig(context, null);
        await result.Success.Should().BeFalse();
    }

    private const string XrayProfile = """
        {"inbounds":[{"protocol":"socks","port":10808},{"protocol":"socks","tag":"v2rayn-dns-in","port":10809}],
         "outbounds":[{"protocol":"freedom","tag":"v2rayn-dns-out"}]}
        """;

    private const string SingboxProfile = """
        {"inbounds":[{"type":"mixed","listen_port":10808}],
         "outbounds":[{"type":"socks","tag":"exit","server":"192.0.2.10","server_port":1024}],"route":{"final":"exit"}}
        """;

    private static async Task<(string Main, JsonNode? Helper)> GenerateCustom(ECoreType core, string content,
        bool singboxHelper = true, bool tun = true, bool advanced = false, string? template = null)
    {
        var config = CoreConfigTestFactory.CreateConfigWithTun(core, false);
        config.CoreBasicItem.EnableCacheFile4Sbox = true;
        config.TunModeItem.EnableTun = tun;
        config.TunModeItem.EnableLegacyProtect = singboxHelper;
        config.TunModeItem.StrictRoute = false;
        config.TunModeItem.AutoSystemDnsToGateway = false;
        config.SimpleDNSItem.RemoteDNS = "https://app.example/dns-query";
        config.SimpleDNSItem.DirectDNS = "192.0.2.34";
        config.SimpleDNSItem.FakeIP = true;
        config.SimpleDNSItem.BlockAAAAQuery = true;
        CoreConfigTestFactory.BindAppManagerConfig(config);
        var routing = await CreateRoutingAsync();
        var source = Path.GetTempFileName();
        var added = new List<DNSItem>();
        try
        {
            if (advanced)
            {
                foreach (var type in new[] { ECoreType.Xray, ECoreType.sing_box })
                {
                    var item = new DNSItem
                    {
                        Id = Guid.NewGuid().ToString(), CoreType = type, Enabled = true,
                        TunDNS = type == ECoreType.Xray ? """{"servers":["192.0.2.35"]}"""
                            : """{"servers":[{"tag":"remote","type":"tcp","server":"192.0.2.35","detour":"proxy"}],"final":"remote"}""",
                    };
                    await SQLiteHelper.Instance.InsertAsync(item);
                    added.Add(item);
                }
            }
            await File.WriteAllTextAsync(source, content);
            var node = new ProfileItem { ConfigType = EConfigType.Custom, CoreType = core, Address = source, PreSocksPort = tun ? 10808 : null };
            var result = await CoreConfigContextBuilder.BuildAll(config, node);
            await result.Success.Should().BeTrue();
            var main = await CoreConfigHandler.GenerateClientConfig(result.MainResult.Context, null);
            await main.Success.Should().BeTrue();
            await (await File.ReadAllTextAsync(source)).Should().BeEqualTo(content);
            await config.SimpleDNSItem.RemoteDNS.Should().BeEqualTo("https://app.example/dns-query");
            JsonNode? helper = null;
            if (result.PreSocksResult != null)
            {
                var helperContext = result.PreSocksResult.Context with { CoreVersion = new SemanticVersion(26, 12, 22) };
                if (template != null)
                {
                    helperContext = helperContext with { FullConfigTemplate = new() { Enabled = true, TunConfig = template } };
                }
                var generated = await CoreConfigHandler.GenerateClientConfig(helperContext, null);
                await generated.Success.Should().BeTrue();
                helper = JsonNode.Parse(generated.Data!.ToString()!);
            }
            return (main.Data!.ToString()!, helper);
        }
        finally
        {
            File.Delete(source);
            foreach (var item in added)
            {
                await SQLiteHelper.Instance.DeleteAsync(item);
            }
            await ConfigDbHandler.RemoveRoutingItem(routing);
        }
    }

    [Test]
    [NotInParallel]
    public async Task SingboxHelper_AvoidsProfileControllerConflict()
    {
        var config = CoreConfigTestFactory.CreateConfigWithTun(ECoreType.sing_box, false);
        CoreConfigTestFactory.BindAppManagerConfig(config);
        var profile = JsonNode.Parse(SingboxProfile)!;
        profile["experimental"] = new JsonObject
        {
            ["clash_api"] = new JsonObject { ["external_controller"] = $"127.0.0.1:{AppManager.Instance.StatePort2}" },
        };
        var (main, helper) = await GenerateCustom(ECoreType.sing_box, profile.ToJsonString());
        await JsonNode.DeepEquals(JsonNode.Parse(main)!["experimental"], profile["experimental"]).Should().BeTrue();
        var experimental = helper!["experimental"]!;
        await (experimental["clash_api"] == null).Should().BeTrue();
    }

    [Test]
    [NotInParallel]
    [Arguments("cache.db", "sing-box-cache.db")]
    [Arguments("sing-box-cache.db", "cache.db")]
    [Arguments("other/cache.db", "cache.db")]
    public async Task SingboxHelper_AvoidsProfileCacheConflict(string primaryCache, string helperCache)
    {
        var profile = JsonNode.Parse(SingboxProfile)!;
        profile["experimental"] = new JsonObject
        {
            ["cache_file"] = new JsonObject { ["enabled"] = true, ["path"] = Utils.GetBinPath(primaryCache) },
        };
        var (main, helper) = await GenerateCustom(ECoreType.sing_box, profile.ToJsonString());
        await JsonNode.DeepEquals(JsonNode.Parse(main)!["experimental"], profile["experimental"]).Should().BeTrue();
        var experimental = helper!["experimental"]!;
        await experimental["cache_file"]!["path"]!.ToString().Should().BeEqualTo(Utils.GetBinPath(helperCache));
    }

    [Test]
    [NotInParallel]
    [Arguments(ECoreType.Xray, true, false)]
    [Arguments(ECoreType.Xray, false, false)]
    [Arguments(ECoreType.Xray, true, true)]
    [Arguments(ECoreType.sing_box, true, false)]
    [Arguments(ECoreType.sing_box, false, false)]
    [Arguments(ECoreType.sing_box, true, true)]
    public async Task CustomDns_MissingOrEmptyUsesAppSettings(ECoreType core, bool tun, bool advanced)
    {
        var xray = core == ECoreType.Xray;
        var profile = JsonNode.Parse(xray ? XrayProfile : SingboxProfile)!;
        if (xray)
        {
            profile["outbounds"]!.AsArray().Insert(0, new JsonObject { ["protocol"] = "DnS", ["tag"] = "resolver" });
        }
        if (tun)
        {
            profile["dns"] = JsonNode.Parse("""{"servers":[]}""");
        }
        var (content, helper) = await GenerateCustom(core, profile.ToJsonString(), tun: tun, advanced: advanced);
        var main = JsonNode.Parse(content)!;
        var expected = advanced ? "192.0.2.35" : "app.example";
        await main["dns"]!.ToString().Should().Contain(expected);
        if (xray)
        {
            await main["routing"]!["rules"]![0]!["outboundTag"]!.ToString().Should().BeEqualTo("v2rayn-dns-out");
        }
        else
        {
            await main["dns"]!["servers"]!.AsArray().Any(s => s!["detour"]?.ToString() == "exit").Should().BeTrue();
        }
        await (helper != null).Should().BeEqualTo(tun);
        if (tun)
        {
            await helper!["dns"]!.ToString().Should().Contain(expected);
        }
    }

    [Test]
    [NotInParallel]
    [Arguments(ECoreType.Xray)]
    [Arguments(ECoreType.sing_box)]
    public async Task CustomDns_OwnTunWithNoDnsGetsAppResolverAndScopedRule(ECoreType core)
    {
        var xray = core == ECoreType.Xray;
        var profile = JsonNode.Parse(xray ? XrayProfile : SingboxProfile)!;
        profile["inbounds"] = new JsonArray(new JsonObject { [xray ? "protocol" : "type"] = xray ? "TuN" : "tun", ["tag"] = "my-tun" });
        var (content, helper) = await GenerateCustom(core, profile.ToJsonString());
        var main = JsonNode.Parse(content)!;
        await (helper == null).Should().BeTrue();
        await main["dns"]!.ToString().Should().Contain("app.example");
        var rule = main[xray ? "routing" : "route"]!["rules"]![0]!;
        await rule["port"]!.ToString().Should().BeEqualTo("53");
        await rule[xray ? "inboundTag" : "inbound"]!.ToString().Should().Contain("my-tun");
    }

    [Test]
    [NotInParallel]
    [Arguments(ECoreType.Xray, Socks, null, 10808)]
    [Arguments(ECoreType.Xray, """{"protocol":"MiXeD","port":"10808"}""", null, 10808)]
    [Arguments(ECoreType.Xray, Socks + """,{"protocol":"TUN"}""", null, 0)]
    [Arguments(ECoreType.sing_box, """{"type":"mixed","listen_port":10808}""", null, 10808)]
    [Arguments(ECoreType.sing_box, """{"type":"tun"}""", null, 0)]
    [Arguments(ECoreType.Xray, Socks + """,{"protocol":"socks","port":10809}""", 10809, 10809)]
    [Arguments(ECoreType.Xray, Socks + """,{"protocol":"socks","port":10809}""", null, null)]
    [Arguments(ECoreType.Xray, """{"protocol":"socks","port":10808,"settings":{"auth":"password"}}""", null, null)]
    [Arguments(ECoreType.sing_box, """{"type":"socks","listen":"192.168.1.1","listen_port":10808}""", null, null)]
    [Arguments(ECoreType.sing_box, """{"type":"socks","listen_port":10808,"users":[{"username":"test"}]}""", null, null)]
    [Arguments(ECoreType.Xray, """{"protocol":"socks","port":10808,"port":10809}""", null, null)]
    public async Task BuildAll_CustomTun_RequiresNativeTunOrOneLocalSocks(
        ECoreType core, string inbounds, int? selected, int? expectedPort)
    {
        var config = CoreConfigTestFactory.CreateConfigWithTun(core, false);
        CoreConfigTestFactory.BindAppManagerConfig(config);
        var routing = await CreateRoutingAsync();
        var source = Path.GetTempFileName();
        var output = Path.GetTempFileName();
        try
        {
            var content = $$"""{"inbounds":[{{inbounds}}]}""";
            await File.WriteAllTextAsync(source, content);
            var node = new ProfileItem { ConfigType = EConfigType.Custom, CoreType = core, Address = source, PreSocksPort = selected };
            var result = await CoreConfigContextBuilder.BuildAll(config, node);
            await result.Success.Should().BeEqualTo(expectedPort != null);
            if (!result.Success)
            {
                return;
            }

            await result.MainResult.Context.IsTunEnabled.Should().BeEqualTo(expectedPort == 0);
            await (result.PreSocksResult?.Context.Node.Port ?? 0).Should().BeEqualTo(expectedPort.Value);
            await (result.PreSocksResult?.Context.IsTunEnabled == true).Should().BeEqualTo(expectedPort > 0);

            // A subscription update must not replace the listener we just checked.
            File.Delete(source);
            var generated = await CoreConfigHandler.GenerateClientConfig(result.MainResult.Context, output);
            await generated.Success.Should().BeTrue();
            await (await File.ReadAllTextAsync(output)).Should().BeEqualTo(content);
        }
        finally
        {
            File.Delete(source);
            File.Delete(output);
            await ConfigDbHandler.RemoveRoutingItem(routing);
        }
    }

    private const string DnsRoute = """{"type":"field","port":"53","network":"tcp,udp","outboundTag":"resolver"}""";

    [Test]
    [NotInParallel]
    [Arguments(DnsRoute, true)]
    [Arguments("""{"inboundTag":["dns-client"],"outboundTag":"proxy"},""" + DnsRoute, true)]
    [Arguments("""{"inboundTag":["local"],"port":53,"outboundTag":"resolver"}""", true)]
    [Arguments("""{"port":"53","network":"udp","outboundTag":"resolver"}""", false)]
    [Arguments("""{"port":"53","inboundTag":["other"],"outboundTag":"resolver"}""", false)]
    [Arguments("""{"port":"53","ip":["192.0.2.1"],"outboundTag":"resolver"}""", false)]
    [Arguments("""{"network":"tcp","outboundTag":"proxy"},""" + DnsRoute, false)]
    [Arguments("""{"port":"53","outboundTag":"proxy"}""", false)]
    [Arguments("", false)]
    public async Task CustomDns_PreservesXrayPolicyAndOnlyAddsMissingSocksRoute(string rules, bool unchanged)
    {
        var content = $$$"""
            {
              "inbounds":[{"protocol":"socks","tag":"local","listen":"127.0.0.1","port":10808}],
              "dns":{"tag":"dns-client","servers":[{"address":"https://dns.example.org/dns-query","domains":["domain:example.org"]},"192.0.2.11"]},
              "outbounds":[{"tag":"proxy","protocol":"freedom"},
                {"tag":"resolver","protocol":"dns","settings":{"rules":[
                  {"action":"hijack","qType":"1,28"},{"action":"return","rCode":5}]}}],
              "routing":{"rules":[{{{rules}}}]}
            }
            """;
        var (main, helper) = await GenerateCustom(ECoreType.Xray, content);
        await (main == content).Should().BeEqualTo(unchanged);
        var original = JsonNode.Parse(content)!;
        var generated = JsonNode.Parse(main)!;
        if (!unchanged)
        {
            var routes = generated["routing"]!["rules"]!.AsArray();
            var first = routes[0]!;
            await first["outboundTag"]!.ToString().Should().BeEqualTo("resolver");
            await first["inboundTag"]![0]!.ToString().Should().BeEqualTo("local");
            await first["ip"]![0]!.ToString().Should().BeEqualTo("127.0.0.1/32");
            await first["network"]!.ToString().Should().BeEqualTo("tcp");
            routes.RemoveAt(0);
        }
        await JsonNode.DeepEquals(original, generated).Should().BeTrue();
        await AssertProfileDns(helper!);
    }

    [Test]
    [NotInParallel]
    public async Task CustomDns_UnaddressedPassthroughCannotDialTheLoopbackMarker()
    {
        const string content = """
            {
              "inbounds":[{"protocol":"socks","tag":"local","port":10808}],
              "dns":{"servers":["192.0.2.11"]},
              "outbounds":[{"tag":"proxy","protocol":"freedom"},
                {"tag":"resolver","protocol":"dns","settings":{"rules":[
                  {"action":"return","qType":"65","rCode":3},{"action":"direct","qType":"16"}]}}],
              "routing":{"rules":[{"port":53,"outboundTag":"resolver"}]}
            }
            """;
        var (main, helper) = await GenerateCustom(ECoreType.Xray, content);
        var config = JsonNode.Parse(main)!;
        var outbounds = config["outbounds"]!.AsArray();
        await outbounds[1]!["settings"]!["rules"]![1]!["action"]!.ToString().Should().BeEqualTo("direct");
        var marker = outbounds[2]!;
        await marker["tag"]!.ToString().Should().BeEqualTo(config["routing"]!["rules"]![0]!["outboundTag"]!.ToString());
        var actions = marker["settings"]!["rules"]!;
        await actions[0]!["rCode"]!.GetValue<int>().Should().BeEqualTo(3);
        await actions[1]!["action"]!.ToString().Should().BeEqualTo("return");
        await actions[1]!["rCode"]!.GetValue<int>().Should().BeEqualTo(5);
        await AssertProfileDns(helper!);
    }

    private static async Task AssertProfileDns(JsonNode helper)
    {
        var dns = helper["dns"]!;
        var server = dns["servers"]!.AsArray().Single()!;
        await server["detour"]!.ToString().Should().BeEqualTo(Global.ProxyTag);
        await server["type"]!.ToString().Should().BeEqualTo("tcp");
        await server["server"]!.ToString().Should().BeEqualTo(Global.Loopback);
        await server["server_port"]!.GetValue<int>().Should().BeEqualTo(53);
        await (dns["rules"] == null).Should().BeTrue();
        await dns["final"]!.ToString().Should().BeEqualTo(server["tag"]!.ToString());
        await helper["route"]!["default_domain_resolver"]!["server"]!.ToString().Should().BeEqualTo(server["tag"]!.ToString());
    }

    [Test]
    [NotInParallel]
    [Arguments(ECoreType.Xray, true)]
    [Arguments(ECoreType.Xray, false)]
    [Arguments(ECoreType.sing_box, true)]
    [Arguments(ECoreType.sing_box, false)]
    public async Task CustomDns_DelegatesWithoutExistingRulesEvenWhenAppHasAdvancedDns(ECoreType core, bool singboxHelper)
    {
        var xray = core == ECoreType.Xray;
        var profile = JsonNode.Parse(xray ? XrayProfile : SingboxProfile)!;
        profile["dns"] = JsonNode.Parse(xray
            ? """{"hosts":{"example.net":"192.0.2.3"},"queryStrategy":"UseIPv4"}"""
            : """{"servers":[{"type":"tls","tag":"secure","server":"192.0.2.6"}],"final":"secure","disable_cache":true}""");
        var (content, helper) = await GenerateCustom(core, profile.ToJsonString(), singboxHelper, advanced: true);
        var main = JsonNode.Parse(content)!;
        await JsonNode.DeepEquals(main["dns"], profile["dns"]).Should().BeTrue();
        var rule = main[xray ? "routing" : "route"]!["rules"]![0]!;
        await rule["port"]!.ToString().Should().BeEqualTo("53");
        if (xray)
        {
            await rule["inboundTag"]![0]!.ToString().Should().BeEqualTo("v2rayn-dns-in-1");
            await rule["outboundTag"]!.ToString().Should().BeEqualTo("v2rayn-dns-out-1");
            await main["outbounds"]![1]!["protocol"]!.ToString().Should().BeEqualTo("dns");
        }
        else
        {
            await rule["action"]!.ToString().Should().BeEqualTo("hijack-dns");
            await rule["inbound"]!.ToString().Should().BeEqualTo(main["inbounds"]![0]!["tag"]!.ToString());
        }
        if (singboxHelper)
        {
            await AssertProfileDns(helper!);
        }
        else
        {
            await helper!["dns"]!["servers"]!.AsArray().Single()!.ToString().Should().BeEqualTo("tcp://127.0.0.1:53");
            var first = helper["routing"]!["rules"]![0]!;
            await first["inboundTag"]![0]!.ToString().Should().BeEqualTo(helper["dns"]!["tag"]!.ToString());
            await first["outboundTag"]!.ToString().Should().BeEqualTo(Global.ProxyTag);
            await (helper["fakedns"] == null).Should().BeTrue();
            var outbound = helper["outbounds"]!.AsArray().Single(o => o!["protocol"]!.ToString() == "dns")!;
            await outbound["settings"]!["rewriteNetwork"]!.ToString().Should().BeEqualTo("tcp");
            await outbound["settings"]!["rules"]![0]!["action"]!.ToString().Should().BeEqualTo("direct");
            await outbound["streamSettings"]!["sockopt"]!["dialerProxy"]!.ToString().Should().BeEqualTo(Global.ProxyTag);
        }
    }

    [Test]
    [NotInParallel]
    [Arguments(true)]
    [Arguments(false)]
    public async Task CustomDns_TunHelperTemplateCannotReplaceProfileResolver(bool singboxHelper)
    {
        var profile = JsonNode.Parse(XrayProfile)!;
        profile["dns"] = JsonNode.Parse("""{"servers":["192.0.2.21"]}""");
        var template = singboxHelper
            ? """{"inbounds":[{"type":"tun","tag":"custom"}],"dns":{"servers":[{"type":"udp","tag":"override","server":"192.0.2.99"}]}}"""
            : """{"inbounds":[{"protocol":"tun","tag":"custom"}],"dns":{"servers":["192.0.2.99"]}}""";
        var (_, helper) = await GenerateCustom(ECoreType.Xray, profile.ToJsonString(), singboxHelper, template: template);
        await helper!["dns"]!.ToString().Should().NotContain("192.0.2.99");
        await helper["dns"]!.ToString().Should().Contain("127.0.0.1");
        var rule = helper[singboxHelper ? "route" : "routing"]!["rules"]![0]!;
        await rule["port"]!.ToString().Should().BeEqualTo("53");
    }

    [Test]
    [NotInParallel]
    [Arguments(ECoreType.Xray)]
    [Arguments(ECoreType.sing_box)]
    public async Task CustomDns_OnlyExemptsCoreQueriesToExplicitPort53Servers(ECoreType core)
    {
        var xray = core == ECoreType.Xray;
        var profile = JsonNode.Parse(xray ? XrayProfile : SingboxProfile)!;
        profile["dns"] = JsonNode.Parse(xray
            ? """{"servers":["192.0.2.1","tcp://[2001:db8::1]:53",{"address":"192.0.2.2","port":5353},"https://192.0.2.3/dns-query","127.0.0.1"]}"""
            : """
              {"servers":[{"type":"udp","server":"192.0.2.1"},{"type":"tcp","server":"2001:db8::1"},
                {"type":"tcp","server":"192.0.2.2","server_port":5353},{"type":"tls","server":"192.0.2.3"}]}
              """);
        var (_, helper) = await GenerateCustom(core, profile.ToJsonString(), singboxHelper: false);
        var rules = helper!["routing"]!["rules"]!.AsArray().OfType<JsonObject>().Where(r => r["port"]?.ToString() == "53").ToList();
        var upstream = rules.First();
        await upstream["outboundTag"]!.ToString().Should().BeEqualTo(Global.DirectTag);
        await upstream["process"]!.AsArray().Count.Should().BeGreaterThan(0);
        await upstream["ip"]!.AsArray().Select(ip => ip!.ToString()).SequenceEqual(["192.0.2.1", "2001:db8::1"]).Should().BeTrue();
        await rules[1]["outboundTag"]!.ToString().Should().BeEqualTo(Global.DnsOutboundTag);
    }
}
