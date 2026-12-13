namespace ServiceLib.Models.Entities;

public class RoutingItem
{
    public const int CurrentRuleVersion = 1;

    [PrimaryKey]
    public string Id { get; set; }

    public string Remarks { get; set; }
    public string Url { get; set; }
    public string RuleSet { get; set; }
    public int RuleNum { get; set; }
    public int RuleVersion { get; set; }
    public bool Enabled { get; set; } = true;
    public string CustomIcon { get; set; }
    public string CustomRulesetPath4Singbox { get; set; }
    public string DomainStrategy { get; set; }
    public string DomainStrategy4Singbox { get; set; }

    /// <summary>
    /// Outbound used for traffic that matches no rule. Empty means the proxy outbound.
    /// </summary>
    public string FinalOutboundTag { get; set; }

    public int Sort { get; set; }
    public bool IsActive { get; set; }
}
