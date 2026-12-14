namespace ServiceLib.Common;

public record RoutingRuleNormalizeResult(List<RulesItem> Rules, string? FinalOutboundTag, bool Changed, int RemovedCount);

public static class RoutingRuleUtils
{
    private static readonly string[] _wildcardIps = ["0.0.0.0/0", "::/0"];
    private static readonly string[] _wildcardPorts = ["0-65535", "1-65535"];
    private static readonly string[] _wildcardNetworks = ["tcp,udp", "udp,tcp"];

    /// <summary>
    /// A rule without any effective constraint: it matches every connection and therefore can
    /// only act as the fallback outbound. Regular expressions are not inspected on purpose.
    /// </summary>
    public static bool IsCatchAllRule(RulesItem? rule, bool ignoreEnabled = false)
    {
        if (rule is null || rule.RuleType == ERuleType.DNS)
        {
            return false;
        }
        if (!rule.Enabled && !ignoreEnabled)
        {
            return false;
        }

        if (rule.InboundTag is { Count: > 0 }
            || rule.Domain is { Count: > 0 }
            || rule.Protocol is { Count: > 0 }
            || rule.Process is { Count: > 0 })
        {
            return false;
        }

        var isWildcardIp = rule.Ip is not { Count: > 0 }
            || rule.Ip.All(it => it is not null && _wildcardIps.Contains(it.Trim()));
        var isWildcardPort = rule.Port.IsNullOrEmpty() || _wildcardPorts.Contains(rule.Port.Trim());
        var isWildcardNetwork = rule.Network.IsNullOrEmpty() || _wildcardNetworks.Contains(rule.Network.Trim());

        return isWildcardIp && isWildcardPort && isWildcardNetwork;
    }

    public static string GetFinalOutboundTag(RoutingItem? routing)
    {
        return routing?.FinalOutboundTag.NullIfEmpty() ?? Global.ProxyTag;
    }

    /// <summary>
    /// Moves the first catch-all rule to the final outbound and drops the routing rules that
    /// became unreachable. DNS rules are kept because they are consumed by the DNS generators.
    /// </summary>
    public static RoutingRuleNormalizeResult Normalize(List<RulesItem>? rules, string? existingFinal = null)
    {
        var list = rules ?? [];
        var index = list.FindIndex(it => IsCatchAllRule(it));
        if (index < 0)
        {
            return new(list, existingFinal.NullIfEmpty(), false, 0);
        }

        var finalTag = list[index].OutboundTag.NullIfEmpty() ?? existingFinal.NullIfEmpty() ?? Global.ProxyTag;
        var normalized = list.Take(index)
            .Concat(list.Skip(index + 1).Where(it => it.RuleType == ERuleType.DNS))
            .ToList();

        return new(normalized, finalTag, true, list.Count - normalized.Count);
    }
}
