namespace ServiceLib.Tests.CoreConfig.Singbox;

public class CoreConfigSingboxRoutingTests : CoreConfigSingboxServiceTestsBase
{
    [Test]
    public async Task GenerateClientConfigContent_RoutingRule_ShouldCombineDomainIpAndProcessIntoLogicalAnd()
    {
        var config = CoreConfigTestFactory.CreateConfig(ECoreType.sing_box);
        CoreConfigTestFactory.BindAppManagerConfig(config);

        var node = CoreConfigTestFactory.CreateSocksNode(ECoreType.sing_box, "n-main", "main");
        var context = CoreConfigTestFactory.CreateContext(config, node, ECoreType.sing_box) with
        {
            RoutingItem = new RoutingItem
            {
                Id = "r-combine-1",
                Remarks = "combine-conditions",
                RuleSet = JsonUtils.Serialize(new List<RulesItem>
                {
                    new()
                    {
                        Enabled = true,
                        RuleType = ERuleType.Routing,
                        OutboundTag = Global.DirectTag,
                        Port = "443",
                        Domain = ["full:combined.example.com"],
                        Ip = ["geoip:cn"],
                        Process = ["browser"],
                    }
                }),
                DomainStrategy = Global.AsIs,
                DomainStrategy4Singbox = string.Empty,
            }
        };

        var result = new CoreConfigSingboxService(context).GenerateClientConfigContent();

        await result.Success.Should().BeTrue().Because($"ret msg: {result.Msg}");
        var cfg = JsonUtils.Deserialize<SingboxConfig>(result.Data!.ToString())!;

        var combinedRules = cfg.route.rules
            .Where(r => r.type == "logical" && r.mode == "and" && r.outbound == Global.DirectTag)
            .ToList();
        await combinedRules.Count.Should().BeEqualTo(1);

        var subRules = combinedRules[0].rules!;
        await subRules.Should().Contain(r => r.domain != null && r.domain.Contains("combined.example.com"));
        // nested geoip must be converted to a rule-set: sing-box >= 1.12 rejects geoip fields
        await subRules.Should().Contain(r => r.rule_set != null && r.rule_set.Contains("geoip-cn") && r.geoip == null);
        await subRules.Should().Contain(r => r.process_name != null && r.process_name.Contains(Utils.GetExeName("browser")));
        await subRules.Should().Contain(r => r.port != null && r.port.Contains(443));

        // the conditions must not be emitted as separate top-level rules (that would be OR semantics)
        await cfg.route.rules.Any(r => r.domain != null && r.domain.Contains("combined.example.com")).Should().BeFalse();
        await cfg.route.rules.Any(r => r.geoip != null).Should().BeFalse();
        await cfg.route.rules.Any(r => r.process_name != null).Should().BeFalse();
    }

    [Test]
    public async Task GenerateClientConfigContent_RoutingRule_ShouldKeepNegatedIpInsideLogicalAnd()
    {
        var config = CoreConfigTestFactory.CreateConfig(ECoreType.sing_box);
        CoreConfigTestFactory.BindAppManagerConfig(config);

        var node = CoreConfigTestFactory.CreateSocksNode(ECoreType.sing_box, "n-main", "main");
        var context = CoreConfigTestFactory.CreateContext(config, node, ECoreType.sing_box) with
        {
            RoutingItem = new RoutingItem
            {
                Id = "r-combine-2",
                Remarks = "combine-negated-ip",
                RuleSet = JsonUtils.Serialize(new List<RulesItem>
                {
                    new()
                    {
                        Enabled = true,
                        RuleType = ERuleType.Routing,
                        OutboundTag = Global.DirectTag,
                        Domain = ["full:negated.example.com"],
                        Ip = ["geoip:cn", "!1.1.1.1"],
                    }
                }),
                DomainStrategy = Global.AsIs,
                DomainStrategy4Singbox = string.Empty,
            }
        };

        var result = new CoreConfigSingboxService(context).GenerateClientConfigContent();

        await result.Success.Should().BeTrue().Because($"ret msg: {result.Msg}");
        var cfg = JsonUtils.Deserialize<SingboxConfig>(result.Data!.ToString())!;

        var combined = cfg.route.rules
            .Single(r => r.type == "logical" && r.mode == "and" && r.outbound == Global.DirectTag);
        var subRules = combined.rules!;

        await subRules.Should().Contain(r => r.domain != null && r.domain.Contains("negated.example.com"));

        var ipRule = subRules.Single(r => r.type == "logical" && r.mode == "or");
        var ipSubRules = ipRule.rules!;
        await ipSubRules.Should().Contain(r => r.rule_set != null && r.rule_set.Contains("geoip-cn") && r.geoip == null);
        await ipSubRules.Should().Contain(r => r.invert == true && r.ip_cidr != null && r.ip_cidr.Contains("1.1.1.1"));
    }

    [Test]
    public async Task GenerateClientConfigContent_RoutingSplit_DirectAndBlock_ShouldApplyRules()
    {
        var config = CoreConfigTestFactory.CreateConfig(ECoreType.sing_box);
        CoreConfigTestFactory.BindAppManagerConfig(config);

        var node = CoreConfigTestFactory.CreateSocksNode(ECoreType.sing_box, "n-main", "main");
        var context = CoreConfigTestFactory.CreateContext(config, node, ECoreType.sing_box) with
        {
            RoutingItem = new RoutingItem
            {
                Id = "r-split-1",
                Remarks = "split-direct-block",
                RuleSet = JsonUtils.Serialize(new List<RulesItem>
                {
                    new()
                    {
                        Enabled = true,
                        RuleType = ERuleType.Routing,
                        OutboundTag = Global.DirectTag,
                        Domain = ["full:direct.example.com"],
                    },
                    new()
                    {
                        Enabled = true,
                        RuleType = ERuleType.Routing,
                        OutboundTag = Global.BlockTag,
                        Domain = ["full:block.example.com"],
                    }
                }),
                DomainStrategy = Global.AsIs,
                DomainStrategy4Singbox = string.Empty,
            }
        };

        var result = new CoreConfigSingboxService(context).GenerateClientConfigContent();

        await result.Success.Should().BeTrue().Because($"ret msg: {result.Msg}");
        var cfg = JsonUtils.Deserialize<SingboxConfig>(result.Data!.ToString())!;

        var hasDirectRule = cfg.route.rules.Any(r =>
            r.domain != null
            && r.domain.Contains("direct.example.com")
            && r.outbound == Global.DirectTag);
        await hasDirectRule.Should().BeTrue();

        var hasBlockRule = cfg.route.rules.Any(r =>
            r.domain != null
            && r.domain.Contains("block.example.com")
            && r.action == "reject");
        await hasBlockRule.Should().BeTrue();
    }

    [Test]
    public async Task GenerateClientConfigContent_RoutingSplit_ByRemark_ShouldGenerateTargetOutbound()
    {
        var config = CoreConfigTestFactory.CreateConfig(ECoreType.sing_box);
        CoreConfigTestFactory.BindAppManagerConfig(config);

        var node = CoreConfigTestFactory.CreateSocksNode(ECoreType.sing_box, "n-main", "main");
        var routeNode = CoreConfigTestFactory.CreateSocksNode(ECoreType.sing_box, "n-route", "route-node");

        var context = CoreConfigTestFactory.CreateContext(config, node, ECoreType.sing_box) with
        {
            RoutingItem = new RoutingItem
            {
                Id = "r-split-2",
                Remarks = "split-remark",
                RuleSet = JsonUtils.Serialize(new List<RulesItem>
                {
                    new()
                    {
                        Enabled = true,
                        RuleType = ERuleType.Routing,
                        OutboundTag = routeNode.Remarks,
                        Domain = ["full:route.example.com"],
                    }
                }),
                DomainStrategy = Global.AsIs,
                DomainStrategy4Singbox = string.Empty,
            }
        };
        context.AllProxiesMap[$"remark:{routeNode.Remarks}"] = routeNode;

        var result = new CoreConfigSingboxService(context).GenerateClientConfigContent();

        await result.Success.Should().BeTrue().Because($"ret msg: {result.Msg}");
        var cfg = JsonUtils.Deserialize<SingboxConfig>(result.Data!.ToString())!;
        var expectedPrefix = $"{routeNode.IndexId}-{Global.ProxyTag}-{routeNode.Remarks}";

        await cfg.outbounds.Should().Contain(o => o.tag.StartsWith(expectedPrefix, StringComparison.Ordinal));

        var hasRouteRule = cfg.route.rules.Any(r =>
            r.domain != null
            && r.domain.Contains("route.example.com")
            && (r.outbound ?? string.Empty).StartsWith(expectedPrefix, StringComparison.Ordinal));
        await hasRouteRule.Should().BeTrue();
    }

    [Test]
    public async Task GenerateClientConfigContent_FinalOutboundTag_ShouldSetRouteFinal()
    {
        var config = CoreConfigTestFactory.CreateConfig(ECoreType.sing_box);
        CoreConfigTestFactory.BindAppManagerConfig(config);

        var node = CoreConfigTestFactory.CreateSocksNode(ECoreType.sing_box, "n-main", "main");
        var context = CoreConfigTestFactory.CreateContext(config, node, ECoreType.sing_box) with
        {
            RoutingItem = new RoutingItem
            {
                Id = "r-final-1",
                Remarks = "final-direct",
                RuleSet = "[]",
                DomainStrategy = Global.AsIs,
                DomainStrategy4Singbox = string.Empty,
                FinalOutboundTag = Global.DirectTag,
            }
        };

        var result = new CoreConfigSingboxService(context).GenerateClientConfigContent();

        await result.Success.Should().BeTrue().Because($"ret msg: {result.Msg}");
        var cfg = JsonUtils.Deserialize<SingboxConfig>(result.Data!.ToString())!;
        await cfg.route.final.Should().BeEqualTo(Global.DirectTag);
    }

    [Test]
    public async Task GenerateClientConfigContent_FinalOutboundBlock_ShouldAppendRejectRule()
    {
        var config = CoreConfigTestFactory.CreateConfig(ECoreType.sing_box);
        CoreConfigTestFactory.BindAppManagerConfig(config);

        var node = CoreConfigTestFactory.CreateSocksNode(ECoreType.sing_box, "n-main", "main");
        var context = CoreConfigTestFactory.CreateContext(config, node, ECoreType.sing_box) with
        {
            RoutingItem = new RoutingItem
            {
                Id = "r-final-2",
                Remarks = "final-block",
                RuleSet = "[]",
                DomainStrategy = Global.AsIs,
                DomainStrategy4Singbox = string.Empty,
                FinalOutboundTag = Global.BlockTag,
            }
        };

        var result = new CoreConfigSingboxService(context).GenerateClientConfigContent();

        await result.Success.Should().BeTrue().Because($"ret msg: {result.Msg}");
        var cfg = JsonUtils.Deserialize<SingboxConfig>(result.Data!.ToString())!;
        await cfg.route.final.Should().BeEqualTo(Global.ProxyTag);
        var lastRule = cfg.route.rules.Last();
        await lastRule.action.Should().BeEqualTo("reject");
        await string.IsNullOrEmpty(lastRule.outbound).Should().BeTrue();
    }

    [Test]
    public async Task GenerateClientConfigContent_FinalOutboundByRemark_ShouldGenerateTargetOutbound()
    {
        var config = CoreConfigTestFactory.CreateConfig(ECoreType.sing_box);
        CoreConfigTestFactory.BindAppManagerConfig(config);

        var node = CoreConfigTestFactory.CreateSocksNode(ECoreType.sing_box, "n-main", "main");
        var finalNode = CoreConfigTestFactory.CreateSocksNode(ECoreType.sing_box, "n-final", "final-node");

        var context = CoreConfigTestFactory.CreateContext(config, node, ECoreType.sing_box) with
        {
            RoutingItem = new RoutingItem
            {
                Id = "r-final-3",
                Remarks = "final-remark",
                RuleSet = "[]",
                DomainStrategy = Global.AsIs,
                DomainStrategy4Singbox = string.Empty,
                FinalOutboundTag = finalNode.Remarks,
            }
        };
        context.AllProxiesMap[$"remark:{finalNode.Remarks}"] = finalNode;

        var result = new CoreConfigSingboxService(context).GenerateClientConfigContent();

        await result.Success.Should().BeTrue().Because($"ret msg: {result.Msg}");
        var cfg = JsonUtils.Deserialize<SingboxConfig>(result.Data!.ToString())!;
        var expectedPrefix = $"{finalNode.IndexId}-{Global.ProxyTag}-{finalNode.Remarks}";
        await cfg.outbounds.Should().Contain(o => o.tag.StartsWith(expectedPrefix, StringComparison.Ordinal));
        await (cfg.route.final ?? string.Empty).StartsWith(expectedPrefix, StringComparison.Ordinal).Should().BeTrue();
    }

    [Test]
    public async Task GenerateClientConfigContent_RoutingRuleWithGeositeAndGeoip_ShouldConvertNestedLogicalRulesToRuleSet()
    {
        // Shape of the "Всё, кроме РФ" (all_except_ru) preset: a single rule carries
        // both a geosite domain and a geoip address, so it becomes a logical-and rule.
        // sing-box >= 1.12 rejects leftover geosite/geoip fields in sub-rules.
        var config = CoreConfigTestFactory.CreateConfig(ECoreType.sing_box);
        CoreConfigTestFactory.BindAppManagerConfig(config);

        var node = CoreConfigTestFactory.CreateSocksNode(ECoreType.sing_box, "n-main", "main");
        var context = CoreConfigTestFactory.CreateContext(config, node, ECoreType.sing_box) with
        {
            RoutingItem = new RoutingItem
            {
                Id = "r-all-except-ru",
                Remarks = "all-except-ru",
                RuleSet = JsonUtils.Serialize(new List<RulesItem>
                {
                    new()
                    {
                        Enabled = true,
                        RuleType = ERuleType.Routing,
                        OutboundTag = Global.DirectTag,
                        Domain = ["geosite:ru-available-only-inside"],
                        Ip = ["geoip:ru"],
                    },
                    new()
                    {
                        Enabled = true,
                        RuleType = ERuleType.Routing,
                        OutboundTag = Global.DirectTag,
                        Ip = ["geoip:cn", "!1.1.1.1"],
                    }
                }),
                DomainStrategy = Global.AsIs,
                DomainStrategy4Singbox = string.Empty,
            }
        };

        var result = new CoreConfigSingboxService(context).GenerateClientConfigContent();

        await result.Success.Should().BeTrue().Because($"ret msg: {result.Msg}");
        var cfg = JsonUtils.Deserialize<SingboxConfig>(result.Data!.ToString())!;

        static IEnumerable<Rule4Sbox> Flatten(IEnumerable<Rule4Sbox> rules) =>
            rules.SelectMany(r => new[] { r }.Concat(r.rules is { Count: > 0 } ? Flatten(r.rules) : []));

        var allRules = Flatten(cfg.route.rules).ToList();
        await allRules.Any(r => r.geosite?.Count > 0).Should().BeFalse();
        await allRules.Any(r => r.geoip?.Count > 0).Should().BeFalse();
        await allRules.Should().Contain(r => r.rule_set != null && r.rule_set.Contains("geosite-ru-available-only-inside"));
        await allRules.Should().Contain(r => r.rule_set != null && r.rule_set.Contains("geoip-ru"));
        await allRules.Should().Contain(r => r.rule_set != null && r.rule_set.Contains("geoip-cn"));

        await cfg.route.rule_set.Should().Contain(t => t.tag == "geosite-ru-available-only-inside");
        await cfg.route.rule_set.Should().Contain(t => t.tag == "geoip-ru");
        await cfg.route.rule_set.Should().Contain(t => t.tag == "geoip-cn");
    }
}
