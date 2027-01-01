namespace ServiceLib.Tests.CoreConfig.Singbox;

public class CoreConfigSingboxDnsTests : CoreConfigSingboxServiceTestsBase
{
    [Test]
    public async Task GenerateClientConfigContent_BootstrapDNS_ShouldConfigurePureIPResolver()
    {
        var bootstrapDns = "8.8.8.8";
        var config = CoreConfigTestFactory.CreateConfigWithBootstrapDNS(ECoreType.sing_box, bootstrapDns);
        CoreConfigTestFactory.BindAppManagerConfig(config);

        var node = CoreConfigTestFactory.CreateSocksNode(ECoreType.sing_box, "n-main", "main");
        var context = CoreConfigTestFactory.CreateContext(config, node, ECoreType.sing_box);

        var result = new CoreConfigSingboxService(context).GenerateClientConfigContent();

        await result.Success.Should().BeTrue().Because($"ret msg: {result.Msg}");
        await config.SimpleDNSItem.BootstrapDNS.Should().BeEqualTo(bootstrapDns);

        var cfg = JsonUtils.Deserialize<SingboxConfig>(result.Data!.ToString())!;
        var bootstrapServer = cfg.dns?.servers.FirstOrDefault(s => s.tag == Global.SingboxLocalDNSTag);
        await bootstrapServer.Should().NotBeNull();
        await bootstrapServer!.server.Should().Contain(bootstrapDns);
    }

    [Test]
    public async Task GenerateClientConfigContent_DnsFallback_LastRuleDirect_ShouldUseDirectFinalDns()
    {
        var config = CoreConfigTestFactory.CreateConfig(ECoreType.sing_box);
        config.SimpleDNSItem.DirectDNS = "1.1.1.1";
        config.SimpleDNSItem.RemoteDNS = "https://9.9.9.9/dns-query";
        CoreConfigTestFactory.BindAppManagerConfig(config);

        var node = CoreConfigTestFactory.CreateSocksNode(ECoreType.sing_box, "n-main", "main");
        var context = CoreConfigTestFactory.CreateContext(config, node, ECoreType.sing_box) with
        {
            RoutingItem = new RoutingItem
            {
                Id = "r-direct-final",
                Remarks = "direct-final",
                RuleSet = JsonUtils.Serialize(new List<RulesItem>
                {
                    new()
                    {
                        Enabled = true,
                        RuleType = ERuleType.Routing,
                        OutboundTag = Global.DirectTag,
                        Ip = ["0.0.0.0/0"],
                        Port = "0-65535",
                        Network = "tcp,udp",
                    }
                }),
                DomainStrategy = Global.AsIs,
                DomainStrategy4Singbox = string.Empty,
            }
        };

        var result = new CoreConfigSingboxService(context).GenerateClientConfigContent();

        await result.Success.Should().BeTrue().Because($"ret msg: {result.Msg}");
        var cfg = JsonUtils.Deserialize<SingboxConfig>(result.Data!.ToString())!;

        await cfg.dns.final.Should().BeEqualTo(Global.SingboxDirectDNSTag);
    }

    [Test]
    public async Task GenerateClientConfigContent_DirectExpectedIPs_NonMatchingRegion_ShouldNotApplyExpectedRule()
    {
        var config =
            CoreConfigTestFactory.CreateConfigWithDirectExpectedIPs(ECoreType.sing_box, "192.168.0.0/16,geoip:cn");
        CoreConfigTestFactory.BindAppManagerConfig(config);

        var node = CoreConfigTestFactory.CreateSocksNode(ECoreType.sing_box, "n-main", "main");
        var context = CoreConfigTestFactory.CreateContext(config, node, ECoreType.sing_box) with
        {
            RoutingItem = new RoutingItem
            {
                Id = "r-dns-direct-unmatched",
                Remarks = "dns-direct-unmatched",
                RuleSet = JsonUtils.Serialize(new List<RulesItem>
                {
                    new()
                    {
                        Enabled = true,
                        RuleType = ERuleType.DNS,
                        OutboundTag = Global.DirectTag,
                        Domain = ["geosite:us"],
                    }
                }),
                DomainStrategy = Global.AsIs,
                DomainStrategy4Singbox = string.Empty,
            }
        };

        var result = new CoreConfigSingboxService(context).GenerateClientConfigContent();

        await result.Success.Should().BeTrue().Because($"ret msg: {result.Msg}");
        var cfg = JsonUtils.Deserialize<SingboxConfig>(result.Data!.ToString())!;

        var hasExpectedRule = cfg.dns.rules?.Any(r =>
            r.server == Global.SingboxDirectDNSTag
            && r.ip_cidr?.Contains("192.168.0.0/16") == true
            && r.rule_set?.Contains("geoip-cn") == true) ?? false;
        await hasExpectedRule.Should().BeFalse();
    }

    [Test]
    [Arguments("geosite:cn", "geosite-cn")]
    [Arguments("geosite:geolocation-cn", "geosite-geolocation-cn")]
    [Arguments("geosite:tld-cn", "geosite-tld-cn")]
    public async Task GenerateClientConfigContent_DirectExpectedIPs_RegionVariant_ShouldApplyExpectedRule(string domainTag,
        string expectedRuleSetTag)
    {
        var config =
            CoreConfigTestFactory.CreateConfigWithDirectExpectedIPs(ECoreType.sing_box, "192.168.0.0/16,geoip:cn,geoip:ir");
        CoreConfigTestFactory.BindAppManagerConfig(config);

        var node = CoreConfigTestFactory.CreateSocksNode(ECoreType.sing_box, "n-main", "main");
        var context = CoreConfigTestFactory.CreateContext(config, node, ECoreType.sing_box) with
        {
            RoutingItem = new RoutingItem
            {
                Id = "r-dns-direct-variant",
                Remarks = "dns-direct-variant",
                RuleSet = JsonUtils.Serialize(new List<RulesItem>
                {
                    new()
                    {
                        Enabled = true, RuleType = ERuleType.DNS, OutboundTag = Global.ProxyTag, Domain = ["geosite:google"],
                    },
                    new()
                    {
                        Enabled = true, RuleType = ERuleType.DNS, OutboundTag = Global.DirectTag, Domain = [domainTag, "full:local.example"],
                    },
                }),
                DomainStrategy = Global.AsIs,
                DomainStrategy4Singbox = string.Empty,
            },
        };

        var result = new CoreConfigSingboxService(context).GenerateClientConfigContent();

        await result.Success.Should().BeTrue().Because($"ret msg: {result.Msg}");
        var cfg = JsonUtils.Deserialize<SingboxConfig>(result.Data!.ToString())!;

        var hasExpectedRule = (cfg.dns.rules?.Any(r =>
                                  r.ip_cidr?.Contains("192.168.0.0/16") == true
                                  && r.action == "respond"
                                  && r.rule_set?.Contains("geoip-cn") == true) ?? false)
                              && (cfg.dns.rules?.Any(r =>
                                  r.server == Global.SingboxDirectDNSTag
                                  && r.rule_set?.Contains(expectedRuleSetTag) == true
                                  && r.domain?.Contains("local.example") != true
                                  && r.action == "evaluate") ?? false);
        await hasExpectedRule.Should().BeTrue();
    }

    [Test]
    public async Task GenerateClientConfigContent_Hosts_ShouldPopulateHostsServerAndDomainResolver()
    {
        var config = CoreConfigTestFactory.CreateConfig(ECoreType.sing_box);
        config.SimpleDNSItem.Hosts = "resolver.example 1.1.1.1";
        config.SimpleDNSItem.DirectDNS = "https://resolver.example/dns-query";
        CoreConfigTestFactory.BindAppManagerConfig(config);

        var node = CoreConfigTestFactory.CreateSocksNode(ECoreType.sing_box, "n-main", "main");
        var context = CoreConfigTestFactory.CreateContext(config, node, ECoreType.sing_box);

        var result = new CoreConfigSingboxService(context).GenerateClientConfigContent();

        await result.Success.Should().BeTrue().Because($"ret msg: {result.Msg}");
        var cfg = JsonUtils.Deserialize<SingboxConfig>(result.Data!.ToString())!;

        var hostsServer = cfg.dns.servers.FirstOrDefault(s => s.tag == Global.SingboxHostsDNSTag);
        await hostsServer.Should().NotBeNull();
        await hostsServer!.predefined.Should().ContainKey("resolver.example");
        await hostsServer.predefined!["resolver.example"].Should().Contain("1.1.1.1");

        var directServer = cfg.dns.servers.FirstOrDefault(s => s.tag == Global.SingboxDirectDNSTag);
        await directServer.Should().NotBeNull();
        await directServer!.domain_resolver.Should().BeEqualTo(Global.SingboxHostsDNSTag);
    }

    [Test]
    public async Task GenerateClientConfigContent_RawDnsEnabled_ShouldUseCustomDnsAndInjectLocalResolver()
    {
        var config = CoreConfigTestFactory.CreateConfig(ECoreType.sing_box);
        CoreConfigTestFactory.BindAppManagerConfig(config);

        var node = CoreConfigTestFactory.CreateSocksNode(ECoreType.sing_box, "n-main", "main");
        var rawDns = new Dns4Sbox
        {
            servers =
            [
                new Server4Sbox { tag = "remote", type = "udp", server = "8.8.8.8", detour = Global.ProxyTag, }
            ],
            rules = [],
        };
        var context = CoreConfigTestFactory.CreateContext(config, node, ECoreType.sing_box) with
        {
            RawDnsItem = new DNSItem
            {
                Id = "dns-raw-1",
                Remarks = "raw",
                Enabled = true,
                CoreType = ECoreType.sing_box,
                NormalDNS = JsonUtils.Serialize(rawDns),
                DomainDNSAddress = "1.1.1.1",
            }
        };

        var result = new CoreConfigSingboxService(context).GenerateClientConfigContent();

        await result.Success.Should().BeTrue().Because($"ret msg: {result.Msg}");
        var cfg = JsonUtils.Deserialize<SingboxConfig>(result.Data!.ToString())!;

        await cfg.dns.servers.Should().Contain(s => s.tag == "remote" && s.type == "udp" && s.server == "8.8.8.8");
        await cfg.dns.servers.Should().Contain(s => s.tag == Global.SingboxLocalDNSTag);
        await cfg.dns.rules.Should().Contain(r => r.clash_mode == nameof(ERuleMode.Global));
        await cfg.dns.rules.Should().Contain(r => r.clash_mode == nameof(ERuleMode.Direct));
    }

    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task GenerateClientConfigContent_MultiDnsServers_ShouldIncludeAllServers(bool parallelQuery)
    {
        var config =
            CoreConfigTestFactory.CreateConfig(ECoreType.sing_box);
        config.SimpleDNSItem.ParallelQuery = parallelQuery;
        config.SimpleDNSItem.DirectDNS = "1.1.1.1,2.2.2.2";
        config.SimpleDNSItem.RemoteDNS = "https://3.3.3.3/dns-query,https://4.4.4.4/dns-query";
        CoreConfigTestFactory.BindAppManagerConfig(config);

        var node = CoreConfigTestFactory.CreateSocksNode(ECoreType.sing_box, "n-main", "main");
        var context = CoreConfigTestFactory.CreateContext(config, node, ECoreType.sing_box) with
        {
            RoutingItem = new RoutingItem
            {
                Id = "r-dns-direct-variant",
                Remarks = "dns-direct-variant",
                RuleSet = JsonUtils.Serialize(new List<RulesItem>
                {
                    new()
                    {
                        Enabled = true,
                        RuleType = ERuleType.DNS,
                        OutboundTag = Global.ProxyTag,
                        Domain = ["geosite:google"],
                    },
                    new()
                    {
                        Enabled = true,
                        RuleType = ERuleType.DNS,
                        OutboundTag = Global.DirectTag,
                        Domain = ["geosite:cn"],
                    },
                }),
                DomainStrategy = Global.AsIs,
                DomainStrategy4Singbox = string.Empty,
            },
        };

        var result = new CoreConfigSingboxService(context).GenerateClientConfigContent();

        await result.Success.Should().BeTrue().Because($"ret msg: {result.Msg}");
        var cfg = JsonUtils.Deserialize<SingboxConfig>(result.Data!.ToString())!;

        await cfg.dns.servers.Where(s => s.tag.StartsWith(Global.SingboxDirectDNSTagPrefix)).Should().HaveCount(2);
        await cfg.dns.servers.Where(s => s.tag.StartsWith(Global.SingboxRemoteDNSTagPrefix)).Should().HaveCount(2);
        if (parallelQuery)
        {
            await cfg.dns.rules.Should().Contain(r => r.race == true);
        }
    }

    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task GenerateClientConfigContent_ClashMode_MultipleServers_ShouldUseAllMatchingServers(bool parallelQuery)
    {
        var config = CoreConfigTestFactory.CreateConfig(ECoreType.sing_box);
        config.SimpleDNSItem.ParallelQuery = parallelQuery;
        config.SimpleDNSItem.DirectDNS = "1.1.1.1,2.2.2.2";
        config.SimpleDNSItem.RemoteDNS = "https://3.3.3.3/dns-query,https://4.4.4.4/dns-query";
        CoreConfigTestFactory.BindAppManagerConfig(config);

        var node = CoreConfigTestFactory.CreateSocksNode(ECoreType.sing_box, "n-main", "main");
        var context = CoreConfigTestFactory.CreateContext(config, node, ECoreType.sing_box);

        var cfg = GenerateConfig(context);

        foreach (var (clashMode, serverPrefix) in new[]
                 {
                     (nameof(ERuleMode.Global), Global.SingboxRemoteDNSTagPrefix),
                     (nameof(ERuleMode.Direct), Global.SingboxDirectDNSTagPrefix),
                 })
        {
            var evaluateRules = cfg.dns.rules
                .Where(r => r.clash_mode == clashMode && r.action == "evaluate")
                .ToList();
            var servers = evaluateRules.Select(r => r.server).OrderBy(s => s, StringComparer.Ordinal).ToList();
            await servers.SequenceEqual([$"{serverPrefix}1", $"{serverPrefix}2"]).Should().BeTrue();

            var respondRules = cfg.dns.rules
                .Where(r => r.action == "respond" && evaluateRules.Any(e => e.tag == r.match_response))
                .ToList();
            await respondRules.Should().HaveCount(2);
            await respondRules.All(r => (r.race == true) == parallelQuery).Should().BeTrue();
        }
    }

    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task GenerateClientConfigContent_ProtectDomain_MultipleServers_ShouldUseAllDirectServers(bool parallelQuery)
    {
        var config = CoreConfigTestFactory.CreateConfig(ECoreType.sing_box);
        config.SimpleDNSItem.ParallelQuery = parallelQuery;
        config.SimpleDNSItem.DirectDNS = "1.1.1.1,2.2.2.2";
        CoreConfigTestFactory.BindAppManagerConfig(config);

        var node = CoreConfigTestFactory.CreateSocksNode(ECoreType.sing_box, "n-main", "main");
        var context = CoreConfigTestFactory.CreateContext(config, node, ECoreType.sing_box) with
        {
            ProtectDomainList = ["protect.example.com"],
        };

        var cfg = GenerateConfig(context);

        var evaluateRules = cfg.dns.rules
            .Where(r => r.domain?.Contains("protect.example.com") == true && r.action == "evaluate")
            .ToList();
        var servers = evaluateRules.Select(r => r.server).OrderBy(s => s, StringComparer.Ordinal).ToList();
        await servers.SequenceEqual([$"{Global.SingboxDirectDNSTagPrefix}1", $"{Global.SingboxDirectDNSTagPrefix}2"])
            .Should().BeTrue();

        var respondRules = cfg.dns.rules
            .Where(r => r.action == "respond" && evaluateRules.Any(e => e.tag == r.match_response))
            .ToList();
        await respondRules.Should().HaveCount(2);
        await respondRules.All(r => (r.race == true) == parallelQuery).Should().BeTrue();
    }

    [Test]
    [Arguments(false, false)]
    [Arguments(true, false)]
    [Arguments(true, true)]
    public async Task Singbox_ShouldAddIPv6OnlyWhenEnabledAndAAAAAllowed(bool enableIPv6, bool blockAAAA)
    {
        var context = CoreConfigTestFactory.CreateFakeIpContext(ECoreType.sing_box, enableIPv6, blockAAAA);
        var config = GenerateConfig(context);
        var fakeDns = config.dns.servers.Single(server => server.type == "fakeip");

        await fakeDns.inet4_range.Should().BeEqualTo("198.18.0.0/15");
        await fakeDns.inet6_range.Should().BeEqualTo(enableIPv6 && !blockAAAA ? "2001:2::/48" : null);
    }

    [Test]
    public async Task GenerateClientConfigContent_BareIpv6DnsAddress_ShouldKeepAddressWithoutPort()
    {
        var config = CoreConfigTestFactory.CreateConfig(ECoreType.sing_box);
        config.SimpleDNSItem.DirectDNS = "2001:4860:4860::8888";
        config.SimpleDNSItem.RemoteDNS = "https://9.9.9.9/dns-query";
        CoreConfigTestFactory.BindAppManagerConfig(config);

        var node = CoreConfigTestFactory.CreateSocksNode(ECoreType.sing_box, "n-main", "main");
        var context = CoreConfigTestFactory.CreateContext(config, node, ECoreType.sing_box);

        var result = new CoreConfigSingboxService(context).GenerateClientConfigContent();

        await result.Success.Should().BeTrue().Because($"ret msg: {result.Msg}");

        var cfg = JsonUtils.Deserialize<SingboxConfig>(result.Data!.ToString())!;
        var directServer = cfg.dns?.servers.FirstOrDefault(s => s.tag == Global.SingboxDirectDNSTag);
        await directServer.Should().NotBeNull();
        await directServer!.server.Should().BeEqualTo("2001:4860:4860::8888");
        await directServer.server_port.Should().BeNull();
    }

    [Test]
    public async Task GenerateClientConfigContent_DnsLocalSuffix_ShouldUseDefaultDirectDialer()
    {
        var config = CoreConfigTestFactory.CreateConfig(ECoreType.sing_box);
        config.SimpleDNSItem.DirectDNS = "https+local://doh.pub/dns-query";
        config.SimpleDNSItem.RemoteDNS = "https://cloudflare-dns.com/dns-query";
        CoreConfigTestFactory.BindAppManagerConfig(config);

        var node = CoreConfigTestFactory.CreateSocksNode(ECoreType.sing_box, "n-main", "main");
        var context = CoreConfigTestFactory.CreateContext(config, node, ECoreType.sing_box);

        var cfg = GenerateConfig(context);

        var directServer = cfg.dns.servers.Single(s => s.tag == Global.SingboxDirectDNSTag);
        await directServer.type.Should().BeEqualTo("https");
        await directServer.server.Should().BeEqualTo("doh.pub");
        await directServer.detour.Should().BeNull();
        await directServer.domain_resolver.Should().BeEqualTo(Global.SingboxLocalDNSTag);

        var proxyRemoteServer = cfg.dns.servers.Single(s => s.tag == Global.SingboxRemoteDNSTag);
        await proxyRemoteServer.type.Should().BeEqualTo("https");
        await proxyRemoteServer.server.Should().BeEqualTo("cloudflare-dns.com");
        await proxyRemoteServer.detour.Should().BeEqualTo(Global.ProxyTag);
        await proxyRemoteServer.domain_resolver.Should().BeNull();
    }

    [Test]
    public async Task GenerateClientConfigContent_AddCommonHostsWithCustomHosts_ShouldNotMutateGlobalPredefinedHosts()
    {
        var originalDnsGoogle = Global.PredefinedHosts["dns.google"].ToList();
        var originalKeys = Global.PredefinedHosts.Keys.ToHashSet(StringComparer.Ordinal);
        var customHost = $"isolated-{Guid.NewGuid():N}.example.test";

        var config = CoreConfigTestFactory.CreateConfig(ECoreType.sing_box);
        config.SimpleDNSItem.AddCommonHosts = true;
        config.SimpleDNSItem.Hosts = $"{customHost} 1.2.3.4\ndns.google 9.9.9.9";
        CoreConfigTestFactory.BindAppManagerConfig(config);

        var node = CoreConfigTestFactory.CreateSocksNode(ECoreType.sing_box, "n-main", "main");
        var context = CoreConfigTestFactory.CreateContext(config, node, ECoreType.sing_box);

        var result = new CoreConfigSingboxService(context).GenerateClientConfigContent();

        await result.Success.Should().BeTrue().Because($"ret msg: {result.Msg}");
        var cfg = JsonUtils.Deserialize<SingboxConfig>(result.Data!.ToString())!;
        var hostsServer = cfg.dns?.servers.FirstOrDefault(s => s.tag == Global.SingboxHostsDNSTag);
        await hostsServer.Should().NotBeNull();
        await hostsServer!.predefined![customHost].SequenceEqual(["1.2.3.4"]).Should().BeTrue();
        await hostsServer.predefined["dns.google"].SequenceEqual(["9.9.9.9"]).Should().BeTrue();

        await Global.PredefinedHosts.ContainsKey(customHost).Should().BeFalse();
        await Global.PredefinedHosts["dns.google"].SequenceEqual(originalDnsGoogle).Should().BeTrue();
        await Global.PredefinedHosts.Keys.ToHashSet(StringComparer.Ordinal).SetEquals(originalKeys).Should().BeTrue();
    }

    [Test]
    [Arguments(null)]
    [Arguments("")]
    [Arguments("   ")]
    public async Task GenerateClientConfigContent_EmptyDnsFields_ShouldFallBackToDefaults(string? dns)
    {
        var config = CoreConfigTestFactory.CreateConfig(ECoreType.sing_box);
        config.SimpleDNSItem.DirectDNS = dns;
        config.SimpleDNSItem.RemoteDNS = dns;
        config.SimpleDNSItem.BootstrapDNS = dns;
        CoreConfigTestFactory.BindAppManagerConfig(config);

        var node = CoreConfigTestFactory.CreateSocksNode(ECoreType.sing_box, "n-main", "main");
        var context = CoreConfigTestFactory.CreateContext(config, node, ECoreType.sing_box);

        var result = new CoreConfigSingboxService(context).GenerateClientConfigContent();

        await result.Success.Should().BeTrue().Because($"ret msg: {result.Msg}");
        var cfg = JsonUtils.Deserialize<SingboxConfig>(result.Data!.ToString())!;
        var tags = cfg.dns?.servers?.Select(s => s.tag).ToList() ?? [];
        await tags.Should().Contain(Global.SingboxLocalDNSTag);
        await tags.Should().Contain(Global.SingboxDirectDNSTag);
        await tags.Should().Contain(Global.SingboxRemoteDNSTag);
        await tags.Should().Contain(cfg.dns!.final);
        await tags.Should().Contain(cfg.route.default_domain_resolver!.server);
    }

    [Test]
    [Arguments("https+local://dns.example/dns-query")]
    [Arguments("192.0.2.1")]
    [Arguments("quic://dns.example")]
    [Arguments("https://dns.example/dns-query,h3://dns.example/dns-query")]
    public async Task RemovedDnsTransports_RejectSavedSettingsWithoutFallback(string value)
    {
        var config = CoreConfigTestFactory.CreateConfig(ECoreType.sing_box);
        config.SimpleDNSItem.RemoteDNS = value;
        await DnsSettingsUtils.IsValidSimple(config.SimpleDNSItem).Should().BeFalse();
        CoreConfigTestFactory.BindAppManagerConfig(config);
        var node = CoreConfigTestFactory.CreateSocksNode(ECoreType.sing_box);
        var ctx = CoreConfigTestFactory.CreateContext(config, node, ECoreType.sing_box);
        var result = new CoreConfigSingboxService(ctx).GenerateClientConfigContent();
        await result.Success.Should().BeFalse();
    }

    [Test]
    public async Task SimpleDns_BlocksBeforeFakeIpAndUsesFirstCatchAll()
    {
        var config = CoreConfigTestFactory.CreateConfig(ECoreType.sing_box);
        config.SimpleDNSItem.FakeIP = true;
        config.SimpleDNSItem.BlockAAAAQuery = true;
        config.SimpleDNSItem.BlockBindingQuery = true;
        CoreConfigTestFactory.BindAppManagerConfig(config);
        var node = CoreConfigTestFactory.CreateSocksNode(ECoreType.sing_box);
        var ctx = CoreConfigTestFactory.CreateContext(config, node, ECoreType.sing_box) with
        {
            RoutingItem = new RoutingItem
            {
                RuleSet = JsonUtils.Serialize(new List<RulesItem>
                {
                    new() { Enabled = true, OutboundTag = Global.ProxyTag },
                    new() { Enabled = true, OutboundTag = Global.DirectTag },
                }),
            },
        };
        var dns = GenerateConfig(ctx).dns!;
        await dns.final.Should().BeEqualTo(Global.SingboxRemoteDNSTag);
        await dns.rules.Take(2).All(r => r.action == "predefined").Should().BeTrue();
        await dns.rules.Take(2).SelectMany(r => r.query_type!).Order().SequenceEqual([28, 64, 65]).Should().BeTrue();
    }

    [Test]
    public async Task AdvancedDns_KeepsTlsAndRuleFieldsWithoutCreatingDuplicateOrUnknownTags()
    {
        const string custom = """
            {"servers":[{"type":"https","tag":"local-local","server":"192.0.2.1",
             "tls":{"enabled":true,"server_name":"dns.example"},"headers":{"X-Test":"test"}}],
             "rules":[{"query_type":"AAAA","action":"reject"}],"final":"local-local"}
            """;
        var config = CoreConfigTestFactory.CreateConfig(ECoreType.sing_box);
        CoreConfigTestFactory.BindAppManagerConfig(config);
        var node = CoreConfigTestFactory.CreateSocksNode(ECoreType.sing_box);
        var ctx = CoreConfigTestFactory.CreateContext(config, node, ECoreType.sing_box) with
        {
            RawDnsItem = new DNSItem { Enabled = true, NormalDNS = custom },
        };
        var result = new CoreConfigSingboxService(ctx).GenerateClientConfigContent();
        await result.Success.Should().BeTrue();
        var output = JsonNode.Parse(result.Data!.ToString()!)!;
        var dns = output["dns"]!;
        var input = JsonNode.Parse(custom)!;
        await JsonNode.DeepEquals(input["servers"]![0], dns["servers"]![0]).Should().BeTrue();
        await dns["rules"]!.AsArray().Any(r => JsonNode.DeepEquals(r, input["rules"]![0])).Should().BeTrue();
        var tags = dns["servers"]!.AsArray().Select(s => s!["tag"]!.ToString()).ToHashSet();
        await tags.Count.Should().BeEqualTo(2);
        await tags.Contains(output["route"]!["default_domain_resolver"]!["server"]!.ToString()).Should().BeTrue();
        await dns["rules"]!.AsArray().All(r => r!["server"] == null || tags.Contains(r["server"]!.ToString())).Should().BeTrue();
    }

    [Test]
    [Arguments("https://dns.google/dns-query,8.8.8.8", "dns.google")]
    [Arguments("1.1.1.1", "cloudflare-dns.com")]
    [Arguments("185.222.222.222", "doh.dns.sb")]
    [Arguments("208.67.222.222", "doh.opendns.com")]
    [Arguments("77.88.8.8", "common.dot.dns.yandex.net")]
    public async Task SavedRemotePresets_KeepProviderAndUseProxiedHttps(string saved, string host)
    {
        var config = CoreConfigTestFactory.CreateConfig(ECoreType.sing_box);
        config.SimpleDNSItem.RemoteDNS = saved;
        CoreConfigTestFactory.BindAppManagerConfig(config);
        var node = CoreConfigTestFactory.CreateSocksNode(ECoreType.sing_box);
        var context = CoreConfigTestFactory.CreateContext(config, node, ECoreType.sing_box);
        var remote = GenerateConfig(context).dns!.servers.Single(s => s.tag.StartsWith(Global.SingboxRemoteDNSTagPrefix));
        await remote.type.Should().BeEqualTo("https");
        await remote.server.Should().BeEqualTo(host);
        await remote.detour.Should().BeEqualTo(Global.ProxyTag);
        await config.SimpleDNSItem.RemoteDNS.Should().BeEqualTo(saved);
    }
}
