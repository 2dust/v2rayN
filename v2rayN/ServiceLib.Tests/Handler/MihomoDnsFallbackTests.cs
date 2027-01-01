using ServiceLib.Tests.CoreConfig;

namespace ServiceLib.Tests.Handler;

public class MihomoDnsFallbackTests
{
    [Test]
    [NotInParallel]
    [Arguments(false)]
    [Arguments(true)]
    public async Task CustomDns_MihomoUsesProfileBeforeApp(bool hasDns)
    {
        var config = CoreConfigTestFactory.CreateConfig();
        config.SimpleDNSItem.RemoteDNS = "https://app.example/dns-query,https://192.0.2.35/dns-query";
        config.SimpleDNSItem.DirectDNS = "https://192.0.2.2/dns-query";
        config.SimpleDNSItem.BootstrapDNS = "https://192.0.2.1/dns-query,https+local://192.0.2.3/dns-query";
        var profile = "rules: ['MATCH,DIRECT']\n" + (hasDns ? "dns: {enable: true, nameserver: [192.0.2.20]}" : "");
        var dns = (await GenerateMihomo(config, profile))["dns"];
        await dns["nameserver"][0].ToString().Should().BeEqualTo(hasDns ? "192.0.2.20" : "https://app.example/dns-query");
        if (!hasDns)
        {
            await dns["respect-rules"].ToString().Should().BeEqualTo("true");
            await dns["proxy-server-nameserver"][0].ToString().Should().BeEqualTo(config.SimpleDNSItem.DirectDNS);
            await dns["default-nameserver"][0].ToString().Should().BeEqualTo("https://192.0.2.1/dns-query#RULES");
            await dns["default-nameserver"][1].ToString().Should().BeEqualTo("https://192.0.2.3/dns-query");
            await dns["nameserver"][1].ToString().Should().BeEqualTo("https://192.0.2.35/dns-query");
        }
    }

    [Test]
    [NotInParallel]
    [Arguments(true, "['MATCH,VPS']", true)]
    [Arguments(true, "['DOMAIN,example.org,DIRECT','MATCH,VPS']", false)]
    [Arguments(false, "['MATCH,VPS']", false)]
    public async Task AppDns_PreservesResolvedAddressesForSingleMatchTun(bool tun, string rules, bool normal)
    {
        var config = CoreConfigTestFactory.CreateConfig();
        config.TunModeItem.EnableTun = tun;
        config.SimpleDNSItem.RemoteDNS = "https://dns.quad9.net/dns-query";
        var dns = (await GenerateMihomo(config, $"rules: {rules}"))["dns"];
        var mode = ((YamlDotNet.RepresentationModel.YamlMappingNode)dns).Children;
        await mode.TryGetValue("enhanced-mode", out var value).Should().BeEqualTo(normal);
        if (normal)
        {
            await value!.ToString().Should().BeEqualTo("normal");
        }
    }

    private static async Task<YamlDotNet.RepresentationModel.YamlMappingNode> GenerateMihomo(
        Config config, string profile)
    {
        CoreConfigTestFactory.BindAppManagerConfig(config);
        var source = Path.GetTempFileName();
        var output = Path.GetTempFileName();
        try
        {
            await File.WriteAllTextAsync(source, profile);
            var node = new ProfileItem { ConfigType = EConfigType.Custom, CoreType = ECoreType.mihomo, Address = source };
            var context = CoreConfigTestFactory.CreateContext(config, node, ECoreType.mihomo);
            await (await CoreConfigHandler.GenerateClientConfig(context, output)).Success.Should().BeTrue();
            return YamlUtils.FromYaml(await File.ReadAllTextAsync(output));
        }
        finally
        {
            File.Delete(source);
            File.Delete(output);
        }
    }
}
