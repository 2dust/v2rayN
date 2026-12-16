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

    [Test]
    [Arguments(-1)]
    [Arguments(3)]
    [Arguments(99)]
    public async Task MoveRoutingRule_PositionOutOfRange_ShouldReturnErrorWithoutMutatingRules(int targetPos)
    {
        var rules = CreateSampleRules();
        var result = await ConfigDbHandler.MoveRoutingRule(rules, 0, EMove.Position, targetPos);

        await result.Should().BeEqualTo(-1);
        await rules.Select(r => r.Id).SequenceEqual(["r0", "r1", "r2"]).Should().BeTrue();
    }

    [Test]
    public async Task MoveRoutingRule_PositionDownwardAndUpward_ShouldPlaceRuleAtExactTargetIndex()
    {
        var rules = CreateSampleRules();
        var downResult = await ConfigDbHandler.MoveRoutingRule(rules, 0, EMove.Position, 2);
        await downResult.Should().BeEqualTo(0);
        await rules.Select(r => r.Id).SequenceEqual(["r1", "r2", "r0"]).Should().BeTrue();

        var upResult = await ConfigDbHandler.MoveRoutingRule(rules, 2, EMove.Position, 1);
        await upResult.Should().BeEqualTo(0);
        await rules.Select(r => r.Id).SequenceEqual(["r1", "r0", "r2"]).Should().BeTrue();

        var noopResult = await ConfigDbHandler.MoveRoutingRule(rules, 1, EMove.Position, 1);
        await noopResult.Should().BeEqualTo(0);
        await rules.Select(r => r.Id).SequenceEqual(["r1", "r0", "r2"]).Should().BeTrue();
    }

    private static List<RulesItem> CreateSampleRules() =>
    [
        new() { Id = "r0", OutboundTag = Global.ProxyTag },
        new() { Id = "r1", OutboundTag = Global.DirectTag },
        new() { Id = "r2", OutboundTag = Global.BlockTag },
    ];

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
