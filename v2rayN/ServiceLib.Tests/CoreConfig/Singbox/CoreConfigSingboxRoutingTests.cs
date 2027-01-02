namespace ServiceLib.Tests.CoreConfig.Singbox;

public class CoreConfigSingboxRoutingTests : CoreConfigSingboxServiceTestsBase
{
    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task GenerateClientConfigContent_TunBridge_ShouldWrapDirectRulesWithOrWithoutSniffing(bool sniffingEnabled)
    {
        var config = CoreConfigTestFactory.CreateConfig(ECoreType.sing_box);
        config.TunModeItem.EnableTun = true;
        config.TunModeItem.EnableBridge = true;
        config.Inbound.First().SniffingEnabled = sniffingEnabled;
        CoreConfigTestFactory.BindAppManagerConfig(config);

        var node = CoreConfigTestFactory.CreateSocksNode(ECoreType.sing_box, "n-bridge", "bridge-node");
        var context = CoreConfigTestFactory.CreateContext(config, node, ECoreType.sing_box) with
        {
            IsTunEnabled = true,
            RoutingItem = new RoutingItem
            {
                Id = "r-bridge",
                Remarks = "bridge-direct",
                RuleSet = JsonUtils.Serialize(new List<RulesItem>
                {
                    new()
                    {
                        Enabled = true,
                        RuleType = ERuleType.Routing,
                        OutboundTag = Global.BlockTag,
                        Ip = ["2.2.2.2"],
                    },
                    new()
                    {
                        Enabled = true,
                        RuleType = ERuleType.Routing,
                        OutboundTag = Global.DirectTag,
                        Ip = ["1.1.1.1"],
                    }
                }),
                DomainStrategy = Global.AsIs,
                DomainStrategy4Singbox = string.Empty,
            },
        };

        var result = new CoreConfigSingboxService(context).GenerateClientConfigContent();

        await result.Success.Should().BeTrue().Because($"ret msg: {result.Msg}");
        var cfg = JsonUtils.Deserialize<SingboxConfig>(result.Data!.ToString())!;
        var bridgeRules = cfg.route.rules.Where(r =>
            r.outbound == Global.SingboxBridgeTag
            && r.inbound?.Contains("tun") == true
            && r.ip_cidr?.Contains("1.1.1.1") == true).ToList();

        await bridgeRules.Count().Should().BeEqualTo(1);
        if (sniffingEnabled)
        {
            var bridgeRuleIndex = cfg.route.rules.IndexOf(bridgeRules[0]);
            var sniffRuleIndex = cfg.route.rules.FindIndex(r => r.action == "sniff");
            await (bridgeRuleIndex < sniffRuleIndex).Should().BeTrue();
        }
        var rejectRuleIndex = cfg.route.rules.FindIndex(r =>
            r.action == "reject" && r.ip_cidr?.Contains("2.2.2.2") == true);
        await (rejectRuleIndex >= 0 && rejectRuleIndex < cfg.route.rules.IndexOf(bridgeRules[0]))
            .Should().BeTrue();
    }

    [Test]
    public async Task GenerateClientConfigContent_TunBridge_ShouldKeepLogicalAndInvertedRulesValid()
    {
        var config = CoreConfigTestFactory.CreateConfig(ECoreType.sing_box);
        config.TunModeItem.EnableTun = true;
        config.TunModeItem.EnableBridge = true;
        config.Inbound.First().SniffingEnabled = false;
        CoreConfigTestFactory.BindAppManagerConfig(config);

        var node = CoreConfigTestFactory.CreateSocksNode(ECoreType.sing_box, "n-bridge-logical", "bridge-logical");
        var context = CoreConfigTestFactory.CreateContext(config, node, ECoreType.sing_box) with
        {
            IsTunEnabled = true,
            RoutingItem = new RoutingItem
            {
                Id = "r-bridge-logical",
                Remarks = "bridge-logical-direct",
                RuleSet = JsonUtils.Serialize(new List<RulesItem>
                {
                    new()
                    {
                        Enabled = true,
                        RuleType = ERuleType.Routing,
                        OutboundTag = Global.DirectTag,
                        Domain = ["full:logical.example.com"],
                        Ip = ["1.1.1.1"],
                    },
                    new()
                    {
                        Enabled = true,
                        RuleType = ERuleType.Routing,
                        OutboundTag = Global.DirectTag,
                        Ip = ["!geoip:cn"],
                    }
                }),
                DomainStrategy = Global.AsIs,
                DomainStrategy4Singbox = string.Empty,
            },
        };

        var result = new CoreConfigSingboxService(context).GenerateClientConfigContent();

        await result.Success.Should().BeTrue().Because($"ret msg: {result.Msg}");
        var cfg = JsonUtils.Deserialize<SingboxConfig>(result.Data!.ToString())!;

        var logicalBridgeRule = cfg.route.rules.Single(r =>
            r.outbound == Global.SingboxBridgeTag
            && r.type == "logical"
            && r.mode == "and"
            && r.rules!.Any(sub => sub.domain?.Contains("logical.example.com") == true));
        await logicalBridgeRule.inbound.Should().BeNull();
        await logicalBridgeRule.preferred_by.Should().BeNull();
        await logicalBridgeRule.rules!.Should().Contain(sub => sub.ip_cidr != null && sub.ip_cidr.Contains("1.1.1.1"));
        await logicalBridgeRule.rules!.Should().Contain(sub =>
            sub.inbound != null && sub.inbound.Contains("tun")
            && sub.preferred_by != null && sub.preferred_by.Contains(Global.SingboxBridgeTag));
        await logicalBridgeRule.rules!.All(sub => sub.outbound == null && sub.action == null).Should().BeTrue();

        var logicalResolveRule = cfg.route.rules.Single(r =>
            r.action == "resolve"
            && r.type == "logical"
            && r.mode == "and"
            && r.rules!.Any(sub => sub.domain?.Contains("logical.example.com") == true));
        await logicalResolveRule.inbound.Should().BeNull();
        await logicalResolveRule.rules!.Should().Contain(sub => sub.inbound != null && sub.inbound.Contains("tun"));
        await logicalResolveRule.rules!.All(sub => sub.outbound == null && sub.action == null).Should().BeTrue();

        var invertedBridgeRule = cfg.route.rules.Single(r =>
            r.outbound == Global.SingboxBridgeTag
            && r.type == "logical"
            && r.mode == "and"
            && r.rules!.Any(sub => sub.invert == true && sub.rule_set?.Contains("geoip-cn") == true));
        await invertedBridgeRule.inbound.Should().BeNull();
        await invertedBridgeRule.preferred_by.Should().BeNull();
        await invertedBridgeRule.rules!.Should().Contain(sub =>
            sub.invert != true
            && sub.inbound != null && sub.inbound.Contains("tun")
            && sub.preferred_by != null && sub.preferred_by.Contains(Global.SingboxBridgeTag));
        await invertedBridgeRule.rules!.All(sub => sub.outbound == null && sub.action == null).Should().BeTrue();
    }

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
        //await combinedRules.Count.Should().BeEqualTo(1);

        var subRules = combinedRules[0].rules!;
        await subRules.Should().Contain(r => r.domain != null && r.domain.Contains("combined.example.com"));
        await subRules.Should().Contain(r => r.rule_set != null && r.rule_set.Contains("geoip-cn") && r.geoip == null);
        await subRules.Should().Contain(r => r.process_name != null && r.process_name.Contains(Utils.GetExeName("browser")));
        await subRules.Should().Contain(r => r.port != null && r.port.Contains(443));
        await (cfg.route.rule_set ?? []).Should().Contain(rs => rs.tag == "geoip-cn");

        // the conditions must not be emitted as separate top-level rules (that would be OR semantics)
        await cfg.route.rules.Any(r => r.domain != null && r.domain.Contains("combined.example.com")).Should().BeFalse();
        await cfg.route.rules.Any(r => r.geoip != null).Should().BeFalse();
        await cfg.route.rules.Any(r => r.rule_set != null && r.rule_set.Contains("geoip-cn")).Should().BeFalse();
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
            .First(r => r.type == "logical" && r.mode == "and" && r.outbound == Global.DirectTag);
        var subRules = combined.rules!;

        await subRules.Should().Contain(r => r.domain != null && r.domain.Contains("negated.example.com"));

        var ipRule = subRules.First(r => r.type == "logical" && r.mode == "or");
        var ipSubRules = ipRule.rules!;
        await ipSubRules.Should().Contain(r => r.rule_set != null && r.rule_set.Contains("geoip-cn") && r.geoip == null);
        await ipSubRules.Should().Contain(r => r.invert == true && r.ip_cidr != null && r.ip_cidr.Contains("1.1.1.1"));
        await (cfg.route.rule_set ?? []).Should().Contain(rs => rs.tag == "geoip-cn");
    }

    [Test]
    public async Task GenerateClientConfigContent_RoutingRule_NegatedIpWithBaseCondition_ShouldWrapInLogicalAndAndConvertRuleset()
    {
        var config = CoreConfigTestFactory.CreateConfig(ECoreType.sing_box);
        CoreConfigTestFactory.BindAppManagerConfig(config);

        var node = CoreConfigTestFactory.CreateSocksNode(ECoreType.sing_box, "n-main", "main");
        var context = CoreConfigTestFactory.CreateContext(config, node, ECoreType.sing_box) with
        {
            RoutingItem = new RoutingItem
            {
                Id = "r-neg-ip-port",
                Remarks = "negated-ip-with-port",
                RuleSet = JsonUtils.Serialize(new List<RulesItem>
                {
                    new()
                    {
                        Enabled = true,
                        RuleType = ERuleType.Routing,
                        OutboundTag = Global.DirectTag,
                        Port = "443",
                        Network = "tcp",
                        Ip = ["!geoip:cn"],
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
            .First(r => r.type == "logical" && r.mode == "and" && r.outbound == Global.DirectTag);
        var subRules = combined.rules!;
        await subRules.Should().Contain(r => r.invert != true && r.port != null && r.port.Contains(443) && r.network != null && r.network.Contains("tcp"));
        await subRules.Should().Contain(r => r.invert == true && r.port == null && r.network == null && r.geoip == null && r.rule_set != null && r.rule_set.Contains("geoip-cn"));
        await (cfg.route.rule_set ?? []).Should().Contain(rs => rs.tag == "geoip-cn");
    }

    [Test]
    public async Task GenerateClientConfigContent_RoutingRule_NegatedIpWithoutBaseCondition_ShouldStayFlatAndConvertRuleset()
    {
        var config = CoreConfigTestFactory.CreateConfig(ECoreType.sing_box);
        CoreConfigTestFactory.BindAppManagerConfig(config);

        var node = CoreConfigTestFactory.CreateSocksNode(ECoreType.sing_box, "n-main", "main");
        var context = CoreConfigTestFactory.CreateContext(config, node, ECoreType.sing_box) with
        {
            RoutingItem = new RoutingItem
            {
                Id = "r-neg-ip-flat",
                Remarks = "negated-ip-flat",
                RuleSet = JsonUtils.Serialize(new List<RulesItem>
                {
                    new()
                    {
                        Enabled = true,
                        RuleType = ERuleType.Routing,
                        OutboundTag = Global.DirectTag,
                        Ip = ["!geoip:cn"],
                    }
                }),
                DomainStrategy = Global.AsIs,
                DomainStrategy4Singbox = string.Empty,
            }
        };

        var result = new CoreConfigSingboxService(context).GenerateClientConfigContent();

        await result.Success.Should().BeTrue().Because($"ret msg: {result.Msg}");
        var cfg = JsonUtils.Deserialize<SingboxConfig>(result.Data!.ToString())!;

        var flatRule = cfg.route.rules
            .First(r => r.type == null && r.invert == true && r.outbound == Global.DirectTag);
        await (flatRule.geoip is null).Should().BeTrue();
        await (flatRule.rule_set ?? []).Should().Contain("geoip-cn");
        await (cfg.route.rule_set ?? []).Should().Contain(rs => rs.tag == "geoip-cn");
    }

    [Test]
    public async Task GenerateClientConfigContent_RoutingRule_CombinedGeositeAndGeoip_ShouldConvertBothNestedRulesets()
    {
        var config = CoreConfigTestFactory.CreateConfig(ECoreType.sing_box);
        CoreConfigTestFactory.BindAppManagerConfig(config);

        var node = CoreConfigTestFactory.CreateSocksNode(ECoreType.sing_box, "n-main", "main");
        var context = CoreConfigTestFactory.CreateContext(config, node, ECoreType.sing_box) with
        {
            RoutingItem = new RoutingItem
            {
                Id = "r-combine-geo",
                Remarks = "combine-geosite-geoip",
                RuleSet = JsonUtils.Serialize(new List<RulesItem>
                {
                    new()
                    {
                        Enabled = true,
                        RuleType = ERuleType.Routing,
                        OutboundTag = Global.DirectTag,
                        Domain = ["geosite:cn"],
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
            .First(r => r.type == "logical" && r.mode == "and" && r.outbound == Global.DirectTag);
        var subRules = combined.rules!;
        await subRules.Should().Contain(r => r.geosite == null && r.rule_set != null && r.rule_set.Contains("geosite-cn"));
        var ipLogical = subRules.First(r => r.type == "logical" && r.mode == "or");
        await ipLogical.rules!.Should().Contain(r => r.geoip == null && r.rule_set != null && r.rule_set.Contains("geoip-cn"));
        await (cfg.route.rule_set ?? []).Should().Contain(rs => rs.tag == "geosite-cn");
        await (cfg.route.rule_set ?? []).Should().Contain(rs => rs.tag == "geoip-cn");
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
    public async Task GenerateClientConfigContent_RoutingRule_PortListWithSpaces_ShouldTrimPortRanges()
    {
        var config = CoreConfigTestFactory.CreateConfig(ECoreType.sing_box);
        CoreConfigTestFactory.BindAppManagerConfig(config);

        var node = CoreConfigTestFactory.CreateSocksNode(ECoreType.sing_box, "n-main", "main");
        var context = CoreConfigTestFactory.CreateContext(config, node, ECoreType.sing_box) with
        {
            RoutingItem = new RoutingItem
            {
                Id = "r-port-spaces",
                Remarks = "port-spaces",
                RuleSet = JsonUtils.Serialize(new List<RulesItem>
                {
                    new()
                    {
                        Enabled = true,
                        RuleType = ERuleType.Routing,
                        OutboundTag = Global.DirectTag,
                        Port = "80, 443, 1000-2000, 3000-4000",
                    }
                }),
                DomainStrategy = Global.AsIs,
                DomainStrategy4Singbox = string.Empty,
            }
        };

        var result = new CoreConfigSingboxService(context).GenerateClientConfigContent();

        await result.Success.Should().BeTrue().Because($"ret msg: {result.Msg}");
        var cfg = JsonUtils.Deserialize<SingboxConfig>(result.Data!.ToString())!;

        var portRule = cfg.route.rules.First(r => r.port_range != null && r.outbound == Global.DirectTag);
        await string.Join(",", portRule.port_range!).Should().BeEqualTo("1000:2000,3000:4000");
        await string.Join(",", portRule.port!).Should().BeEqualTo("80,443");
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

    //[Test]
    //[Arguments(Global.AsIs, Global.IPOnDemand, 1)]
    //[Arguments(Global.AsIs, Global.IPIfNonMatch, 2)]
    //[Arguments(Global.IPOnDemand, "", 1)]
    //[Arguments(Global.IPOnDemand, Global.AsIs, 0)]
    //public async Task GenerateClientConfigContent_RoutingDomainStrategy_ShouldOverrideGlobalStrategy(
    //    string globalStrategy, string routingStrategy, int expected)
    //{
    //    var config = CoreConfigTestFactory.CreateConfig(ECoreType.sing_box);
    //    config.RoutingBasicItem.DomainStrategy = globalStrategy;
    //    CoreConfigTestFactory.BindAppManagerConfig(config);

    //    var node = CoreConfigTestFactory.CreateSocksNode(ECoreType.sing_box, "n-main", "main");
    //    var context = CoreConfigTestFactory.CreateContext(config, node, ECoreType.sing_box) with
    //    {
    //        RoutingItem = new RoutingItem
    //        {
    //            Id = "r-strategy",
    //            Remarks = "routing-strategy",
    //            RuleSet = JsonUtils.Serialize(new List<RulesItem>
    //            {
    //                new()
    //                {
    //                    Enabled = true,
    //                    RuleType = ERuleType.Routing,
    //                    OutboundTag = Global.DirectTag,
    //                    Ip = ["10.1.0.0/16"],
    //                }
    //            }),
    //            DomainStrategy = routingStrategy,
    //            DomainStrategy4Singbox = string.Empty,
    //        }
    //    };

    //    var result = new CoreConfigSingboxService(context).GenerateClientConfigContent();

    //    await result.Success.Should().BeTrue().Because($"ret msg: {result.Msg}");
    //    var rules = JsonUtils.Deserialize<SingboxConfig>(result.Data!.ToString())!.route.rules;
    //    var resolveIndex = rules.FindIndex(r => r.action == "resolve");
    //    var ipIndex = rules.FindIndex(r => r.ip_cidr?.Contains("10.1.0.0/16") == true);

    //    // 0: never resolved, 1: resolved before the IP rule, 2: resolved after the first pass
    //    var actual = resolveIndex < 0 ? 0 : resolveIndex < ipIndex ? 1 : 2;
    //    await actual.Should().BeEqualTo(expected);
    //}
}
