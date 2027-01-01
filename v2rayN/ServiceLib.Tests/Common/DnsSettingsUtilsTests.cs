namespace ServiceLib.Tests.Common;

public class DnsSettingsUtilsTests
{
    [Test]
    [Arguments("127.0.0.1:5353", false)]
    [Arguments("2001:db8::1", false)]
    [Arguments("https://[2001:db8::1]:8443/dns-query", true)]
    [Arguments("https+local://dns.example/dns-query", false)]
    [Arguments("localhost", false)]
    [Arguments("https://dns.example/dns-query, https://dns2.example/dns-query", true)]
    [Arguments("https://dns.example/dns-query#DIRECT", false)]
    [Arguments("https://dns.example/dns-query,tls://dns.example", false)]
    [Arguments("https://", false)]
    [Arguments("ftp://resolver.example", false)]
    [Arguments("https://user@resolver.example/dns-query", false)]
    [Arguments("https://resolver.example:65536", false)]
    [Arguments("1.1.1.1, bad host", false)]
    [Arguments(",", false)]
    public async Task SimpleDns_ValidatesEveryAddress(string address, bool valid)
    {
        await DnsSettingsUtils.IsValidSimple(new() { RemoteDNS = address }).Should().BeEqualTo(valid);
    }

    [Test]
    public async Task FakeIp_OnlyValidatesEnabledAddressFamilies()
    {
        var item = new SimpleDNSItem { FakeIP = true, FakeIPRange = "192.0.2.1/32", FakeIPv6 = true, FakeIPv6Range = "invalid" };
        await DnsSettingsUtils.IsValidSimple(item).Should().BeFalse();
        item.FakeIPRange = "198.18.0.0/15";
        await DnsSettingsUtils.IsValidSimple(item).Should().BeFalse();
        item.BlockAAAAQuery = true;
        await DnsSettingsUtils.IsValidSimple(item).Should().BeTrue();
    }

    [Test]
    public async Task AdvancedDns_CollectsNestedScalarAndListRulesForUpdates()
    {
        const string dns = """
            {"rules":[{"rules":[{"rule_set":"geosite-local","query_type":"AAAA"},
                {"rule_set":["geoip-test","custom"]},{"geosite":["example"]}]}]}
            """;
        List<string> ips = [];
        List<string> sites = [];
        DnsSettingsUtils.CollectRuleSets(dns, ips, sites);
        await ips.SequenceEqual(["test"]).Should().BeTrue();
        await sites.SequenceEqual(["local", "example"]).Should().BeTrue();
    }

    [Test]
    [Arguments(ECoreType.Xray, "[]")]
    [Arguments(ECoreType.Xray, """{"servers":{}}""")]
    [Arguments(ECoreType.Xray, """{"servers":["1.1.1.1"],"servers":["8.8.8.8"]}""")]
    [Arguments(ECoreType.sing_box, """{"servers":null}""")]
    [Arguments(ECoreType.sing_box, """{"servers":[null]}""")]
    [Arguments(ECoreType.sing_box, """{"servers":[{"type":"local"}],"rules":[null]}""")]
    public async Task InvalidCustomDns_ReturnsAnErrorInsteadOfFallingBack(ECoreType core, string value)
    {
        await DnsSettingsUtils.IsValidCustom(core, value).Should().BeFalse();
    }

    [Test]
    [Arguments("tls")]
    [Arguments("quic")]
    [Arguments("h3")]
    public async Task AdvancedDns_RespectsCoreTransportSupport(string type)
    {
        var address = $"{type}://dns.example";
        await DnsSettingsUtils.IsValidCustom(ECoreType.sing_box, $$"""{"servers":[{"type":"{{type}}","server":"192.0.2.1"}]}""").Should().BeTrue();
        await DnsSettingsUtils.IsValidCustom(ECoreType.Xray, $"1.1.1.1,{address}").Should().BeFalse();
        await DnsSettingsUtils.IsValidCustom(ECoreType.Xray, $$"""{"servers":["{{address}}"]}""").Should().BeFalse();
        await DnsSettingsUtils.IsValidCustom(ECoreType.Xray, $$"""{"servers":[{"address":"{{address}}"}]}""").Should().BeFalse();
        await DnsSettingsUtils.IsValidDomainDns(ECoreType.Xray, address).Should().BeFalse();
        await DnsSettingsUtils.IsValidDomainDns(ECoreType.sing_box, address).Should().BeFalse();
    }

    [Test]
    public async Task AdvancedXray_KeepsLocalAndNativeResolvers()
    {
        const string dns = """{"servers":["localhost","fakedns","https+local://dns.example/dns-query",{"address":"tcp://[::1]:5353"}]}""";
        await DnsSettingsUtils.IsValidCustom(ECoreType.Xray, dns).Should().BeTrue();
    }
}
