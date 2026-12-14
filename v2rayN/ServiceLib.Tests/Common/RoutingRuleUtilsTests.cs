namespace ServiceLib.Tests.Common;

public class RoutingRuleUtilsTests
{
    private static RulesItem RoutingRule() => new()
    {
        Enabled = true,
        RuleType = ERuleType.Routing,
        OutboundTag = Global.ProxyTag,
    };

    [Test]
    public async Task IsCatchAllRule_EmptyRule_IsCatchAll()
    {
        await RoutingRuleUtils.IsCatchAllRule(RoutingRule()).Should().BeTrue();
    }

    [Test]
    public async Task IsCatchAllRule_WildcardValues_AreCatchAll()
    {
        var rule = RoutingRule();
        rule.Port = "0-65535";
        rule.Ip = ["0.0.0.0/0", "::/0"];
        rule.Network = "tcp,udp";

        await RoutingRuleUtils.IsCatchAllRule(rule).Should().BeTrue();
    }

    [Test]
    public async Task IsCatchAllRule_SingleCondition_IsNotCatchAll()
    {
        var inbound = RoutingRule();
        inbound.InboundTag = ["socks"];
        await RoutingRuleUtils.IsCatchAllRule(inbound).Should().BeFalse();

        var port = RoutingRule();
        port.Port = "443";
        await RoutingRuleUtils.IsCatchAllRule(port).Should().BeFalse();

        var ip = RoutingRule();
        ip.Ip = ["geoip:cn"];
        await RoutingRuleUtils.IsCatchAllRule(ip).Should().BeFalse();
    }

    [Test]
    public async Task IsCatchAllRule_AllowingRegularExpression_IsNotCatchAll()
    {
        var rule = RoutingRule();
        rule.Domain = ["regexp:.*"];

        await RoutingRuleUtils.IsCatchAllRule(rule).Should().BeFalse();
    }

    [Test]
    public async Task IsCatchAllRule_DnsOrDisabledRule_IsNotCatchAllUnlessForced()
    {
        var dns = RoutingRule();
        dns.RuleType = ERuleType.DNS;
        await RoutingRuleUtils.IsCatchAllRule(dns).Should().BeFalse();

        var disabled = RoutingRule();
        disabled.Enabled = false;
        await RoutingRuleUtils.IsCatchAllRule(disabled).Should().BeFalse();
        await RoutingRuleUtils.IsCatchAllRule(disabled, true).Should().BeTrue();
    }

    [Test]
    public async Task Normalize_TrailingCatchAll_BecomesFinalOutbound()
    {
        var catchAll = RoutingRule();
        catchAll.OutboundTag = Global.DirectTag;
        var rules = new List<RulesItem>
        {
            new()
            {
                Enabled = true,
                RuleType = ERuleType.Routing,
                OutboundTag = Global.ProxyTag,
                Domain = ["full:example.com"],
            },
            catchAll,
        };

        var result = RoutingRuleUtils.Normalize(rules, null);

        await result.Changed.Should().BeTrue();
        await result.Rules.Count.Should().BeEqualTo(1);
        await result.RemovedCount.Should().BeEqualTo(1);
        await result.FinalOutboundTag.Should().BeEqualTo(Global.DirectTag);
    }

    [Test]
    public async Task Normalize_FirstCatchAll_DropsLaterRoutingRulesAndKeepsDnsRules()
    {
        var catchAll = RoutingRule();
        catchAll.OutboundTag = Global.DirectTag;
        var rules = new List<RulesItem>
        {
            new()
            {
                Enabled = true,
                RuleType = ERuleType.Routing,
                OutboundTag = Global.ProxyTag,
                Domain = ["full:before.example.com"],
            },
            catchAll,
            new()
            {
                Enabled = true,
                RuleType = ERuleType.Routing,
                OutboundTag = Global.ProxyTag,
                Domain = ["full:unreachable.example.com"],
            },
            new()
            {
                Enabled = true,
                RuleType = ERuleType.DNS,
                OutboundTag = "cloudflare",
                Domain = ["full:dns.example.com"],
            },
        };

        var result = RoutingRuleUtils.Normalize(rules, null);

        await result.Changed.Should().BeTrue();
        await result.FinalOutboundTag.Should().BeEqualTo(Global.DirectTag);
        await result.Rules.Count.Should().BeEqualTo(2);
        await result.Rules.Any(it => it.RuleType == ERuleType.DNS).Should().BeTrue();
        await result.Rules.Any(it => it.Domain?.Contains("full:unreachable.example.com") == true).Should().BeFalse();
        await result.Rules.Any(it => it.Domain?.Contains("full:before.example.com") == true).Should().BeTrue();
    }

    [Test]
    public async Task Normalize_NoCatchAll_KeepsRulesAndExistingFinal()
    {
        var rules = new List<RulesItem>
        {
            new()
            {
                Enabled = true,
                RuleType = ERuleType.Routing,
                OutboundTag = Global.ProxyTag,
                Domain = ["full:example.com"],
            },
        };

        var result = RoutingRuleUtils.Normalize(rules, Global.DirectTag);

        await result.Changed.Should().BeFalse();
        await result.Rules.Count.Should().BeEqualTo(1);
        await result.FinalOutboundTag.Should().BeEqualTo(Global.DirectTag);
    }

    [Test]
    public async Task Normalize_CatchAllWithoutOutbound_FallsBackToProxy()
    {
        var result = RoutingRuleUtils.Normalize([RoutingRule()], null);

        await result.Changed.Should().BeTrue();
        await result.Rules.Count.Should().BeEqualTo(0);
        await result.FinalOutboundTag.Should().BeEqualTo(Global.ProxyTag);
    }

    [Test]
    public async Task GetFinalOutboundTag_UsesStoredValueOrProxy()
    {
        await RoutingRuleUtils.GetFinalOutboundTag(null).Should().BeEqualTo(Global.ProxyTag);
        await RoutingRuleUtils.GetFinalOutboundTag(new RoutingItem()).Should().BeEqualTo(Global.ProxyTag);
        await RoutingRuleUtils.GetFinalOutboundTag(new RoutingItem { FinalOutboundTag = Global.DirectTag })
            .Should().BeEqualTo(Global.DirectTag);
    }
}
