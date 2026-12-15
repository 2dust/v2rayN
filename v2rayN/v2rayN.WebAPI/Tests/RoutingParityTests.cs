using System.Text.Json;
using ServiceLib.Helper;
using v2rayN.WebAPI.Services;

namespace v2rayN.WebAPI.Tests;

[NotInParallel]
public class RoutingParityTests
{
    [Test]
    public async Task RoutingProfileApiEntityCarriesAllDesktopFieldsAcrossJsonRoundTrip()
    {
        var original = new RoutingItem
        {
            Id = "route-profile",
            Remarks = "locked rules",
            Url = "https://rules.example/list.json",
            RuleSet = "[]",
            RuleNum = 0,
            Enabled = false,
            CustomIcon = "custom-icon",
            CustomRulesetPath4Singbox = "/srv/rules/custom.srs",
            DomainStrategy = "UseIP",
            DomainStrategy4Singbox = "prefer_ipv4",
            FinalOutboundTag = "direct",
            Sort = 19,
            IsActive = true,
        };
        var json = JsonSerializer.Serialize(original, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        var reloaded = JsonSerializer.Deserialize<RoutingItem>(json, new JsonSerializerOptions(JsonSerializerDefaults.Web))!;

        await reloaded.Id.Should().BeEqualTo(original.Id);
        await reloaded.Remarks.Should().BeEqualTo(original.Remarks);
        await reloaded.Url.Should().BeEqualTo(original.Url);
        await reloaded.RuleSet.Should().BeEqualTo(original.RuleSet);
        await reloaded.RuleNum.Should().BeEqualTo(original.RuleNum);
        await reloaded.Enabled.Should().BeEqualTo(original.Enabled);
        await reloaded.CustomIcon.Should().BeEqualTo(original.CustomIcon);
        await reloaded.CustomRulesetPath4Singbox.Should().BeEqualTo(original.CustomRulesetPath4Singbox);
        await reloaded.DomainStrategy.Should().BeEqualTo(original.DomainStrategy);
        await reloaded.DomainStrategy4Singbox.Should().BeEqualTo(original.DomainStrategy4Singbox);
        await reloaded.FinalOutboundTag.Should().BeEqualTo(original.FinalOutboundTag);
        await reloaded.Sort.Should().BeEqualTo(original.Sort);
        await reloaded.IsActive.Should().BeEqualTo(original.IsActive);
    }

    [Test]
    public async Task RoutingRuleEntityCarriesEveryDesktopMatcherAndControlField()
    {
        var original = new RulesItem
        {
            Id = "rule-id",
            Port = "80,443",
            Network = "tcp,udp",
            InboundTag = ["socks", "tun"],
            OutboundTag = "proxy",
            Ip = ["geoip:cn"],
            Domain = ["domain:example.com"],
            Protocol = ["http", "tls"],
            Process = ["browser"],
            Enabled = false,
            Remarks = "web rule",
            RuleType = ERuleType.Routing,
        };
        var json = JsonSerializer.Serialize(original, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        var reloaded = JsonSerializer.Deserialize<RulesItem>(json, new JsonSerializerOptions(JsonSerializerDefaults.Web))!;

        await reloaded.Id.Should().BeEqualTo(original.Id);
        await reloaded.Type.Should().BeEqualTo(original.Type);
        await reloaded.Port.Should().BeEqualTo(original.Port);
        await reloaded.Network.Should().BeEqualTo(original.Network);
        await reloaded.InboundTag!.SequenceEqual(original.InboundTag!).Should().BeTrue();
        await reloaded.OutboundTag.Should().BeEqualTo(original.OutboundTag);
        await reloaded.Ip!.SequenceEqual(original.Ip!).Should().BeTrue();
        await reloaded.Domain!.SequenceEqual(original.Domain!).Should().BeTrue();
        await reloaded.Protocol!.SequenceEqual(original.Protocol!).Should().BeTrue();
        await reloaded.Process!.SequenceEqual(original.Process!).Should().BeTrue();
        await reloaded.Enabled.Should().BeEqualTo(original.Enabled);
        await reloaded.Remarks.Should().BeEqualTo(original.Remarks);
        await reloaded.RuleType.Should().BeEqualTo(original.RuleType);
    }

    [Test]
    public async Task SaveRoutingProfileAsyncSetsCurrentRuleVersionToPreserveCombinedRulesAcrossStartupMigration()
    {
        var config = SniffingSettingsIntegrationTests.CreateConfig();
        SniffingSettingsIntegrationTests.BindAppManagerConfig(config);
        SQLiteHelper.Instance.CreateTable<RoutingItem>();
        SQLiteHelper.Instance.CreateTable<DNSItem>();
        SQLiteHelper.Instance.CreateTable<FullConfigTemplateItem>();

        var runtime = new V2rayRuntime(new EventHub(), new LogBuffer(), null!, null!, null!);
        var combinedRules = new List<RulesItem>
        {
            new()
            {
                Enabled = true,
                RuleType = ERuleType.Routing,
                OutboundTag = Global.DirectTag,
                Domain = ["full:combined.example.test"],
                Ip = ["1.1.1.1"],
            },
        };
        var input = new RoutingItem
        {
            Remarks = $"web-combined-{Guid.NewGuid():N}",
            DomainStrategy = Global.AsIs,
            DomainStrategy4Singbox = string.Empty,
            RuleSet = JsonUtils.Serialize(combinedRules, false),
        };

        RoutingItem? created = null;
        try
        {
            var result = await runtime.SaveRoutingProfileAsync(input);
            await result.Success.Should().BeTrue();

            var items = await ConfigDbQuery.RoutingItems() ?? [];
            created = items.Single(route => route.Remarks == input.Remarks);
            await created.RuleVersion.Should().BeEqualTo(RoutingItem.CurrentRuleVersion);

            await ConfigDbHandler.MigrateRoutingRuleConditions();

            var afterMigration = await ConfigDbQuery.GetRoutingItem(created.Id);
            await afterMigration.Should().NotBeNull();
            var rulesAfterMigration = JsonUtils.Deserialize<List<RulesItem>>(afterMigration!.RuleSet) ?? [];
            await rulesAfterMigration.Count.Should().BeEqualTo(1);
            await (rulesAfterMigration[0].Domain is { Count: 1 } && rulesAfterMigration[0].Ip is { Count: 1 }).Should().BeTrue();
        }
        finally
        {
            if (created is not null)
            {
                await ConfigDbHandler.RemoveRoutingItem(created);
            }
        }
    }
}
