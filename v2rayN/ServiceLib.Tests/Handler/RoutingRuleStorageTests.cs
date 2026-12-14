namespace ServiceLib.Tests.Handler;

[NotInParallel]
public class RoutingRuleStorageTests
{
    [Test]
    public async Task AddBatchRoutingRules_MovesCatchAllRuleToFinalOutbound()
    {
        SQLiteHelper.Instance.CreateTable<RoutingItem>();
        var item = NewRoutingItem("normalize-rule");
        var rules = new List<RulesItem>
        {
            new()
            {
                Enabled = true,
                RuleType = ERuleType.Routing,
                OutboundTag = Global.ProxyTag,
                Domain = ["full:example.com"],
            },
            new()
            {
                Enabled = true,
                RuleType = ERuleType.Routing,
                OutboundTag = Global.DirectTag,
                Port = "0-65535",
            },
        };

        try
        {
            await (await ConfigDbHandler.AddBatchRoutingRules(item, JsonUtils.Serialize(rules))).Should().BeEqualTo(0);

            var saved = await ConfigDbQuery.GetRoutingItem(item.Id);
            await saved.Should().NotBeNull();
            await saved!.FinalOutboundTag.Should().BeEqualTo(Global.DirectTag);
            await saved.RuleNum.Should().BeEqualTo(1);
        }
        finally
        {
            await ConfigDbHandler.RemoveRoutingItem(item);
        }
    }

    [Test]
    public async Task MigrateRoutingRuleFinal_ConvertsLegacyProfiles()
    {
        SQLiteHelper.Instance.CreateTable<RoutingItem>();
        var item = NewRoutingItem("legacy-rule");
        item.RuleNum = 1;
        item.RuleSet = JsonUtils.Serialize(new List<RulesItem>
        {
            new()
            {
                Enabled = true,
                RuleType = ERuleType.Routing,
                OutboundTag = Global.DirectTag,
                Port = "0-65535",
            },
        }, false);

        try
        {
            await (await ConfigDbHandler.SaveRoutingItem(item)).Should().BeEqualTo(0);

            await ConfigDbHandler.MigrateRoutingRuleFinal();

            var saved = await ConfigDbQuery.GetRoutingItem(item.Id);
            await saved.Should().NotBeNull();
            await saved!.FinalOutboundTag.Should().BeEqualTo(Global.DirectTag);
            await saved.RuleNum.Should().BeEqualTo(0);
            await JsonUtils.Deserialize<List<RulesItem>>(saved.RuleSet)!.Count.Should().BeEqualTo(0);
        }
        finally
        {
            await ConfigDbHandler.RemoveRoutingItem(item);
        }
    }

    private static RoutingItem NewRoutingItem(string remarks)
    {
        return new RoutingItem
        {
            Id = Guid.NewGuid().ToString("N"),
            Remarks = $"{remarks}-{Guid.NewGuid():N}",
            DomainStrategy = Global.AsIs,
            DomainStrategy4Singbox = string.Empty,
            RuleSet = "[]",
        };
    }
}
