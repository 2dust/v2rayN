namespace ServiceLib.Tests.CoreConfig.V2ray;

/// <summary>
/// Helpers shared by the generated-config tests of the Xray (v2ray) core.
/// </summary>
public abstract class CoreConfigV2rayServiceTestsBase
{
    protected static CoreConfigContext CreateContextWithDnsRules(Config config, params RulesItem[] rules)
    {
        var node = CoreConfigTestFactory.CreateVmessNode(ECoreType.Xray, "n-main", "main");
        return CoreConfigTestFactory.CreateContext(config, node, ECoreType.Xray) with
        {
            RoutingItem = new RoutingItem
            {
                Id = "r-dns-rules",
                Remarks = "dns-rules",
                RuleSet = JsonUtils.Serialize(rules.ToList()),
                DomainStrategy = Global.AsIs,
                DomainStrategy4Singbox = string.Empty,
            }
        };
    }

    protected static List<DnsServer4Ray> GenerateDnsServers(CoreConfigContext context)
    {
        var generated = GenerateConfig(context);
        var dns = JsonUtils.Deserialize<Dns4Ray>(JsonUtils.Serialize(generated.dns))!;
        return dns.servers
            .Select(s => JsonUtils.Deserialize<DnsServer4Ray>(JsonUtils.Serialize(s)))
            .Where(s => s is not null)
            .Cast<DnsServer4Ray>()
            .ToList();
    }

    protected static V2rayConfig GenerateConfig(CoreConfigContext context)
    {
        var result = new CoreConfigV2rayService(context).GenerateClientConfigContent();
        if (result.Success != true)
        {
            throw new InvalidOperationException(result.Msg ?? "config generation failed");
        }
        return JsonUtils.Deserialize<V2rayConfig>(result.Data!.ToString())!;
    }

    protected static async Task<V2rayConfig> GenerateConfig(Config config)
    {
        CoreConfigTestFactory.BindAppManagerConfig(config);
        var node = CoreConfigTestFactory.CreateVmessNode(ECoreType.Xray);
        var context = CoreConfigTestFactory.CreateContext(config, node, ECoreType.Xray);
        var result = new CoreConfigV2rayService(context).GenerateClientConfigContent();

        await result.Success.Should().BeTrue();
        var generated = JsonUtils.Deserialize<V2rayConfig>(result.Data!.ToString());
        await generated.Should().NotBeNull();
        return generated!;
    }
}
