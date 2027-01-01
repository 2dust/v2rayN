namespace ServiceLib.Tests.Common;

public class DnsPresetTests
{
    [Test]
    public async Task BuiltInDefaults_UseQuad9OverHttps()
    {
        var item = ConfigDbHandler.InitBuiltinSimpleDNS();
        await item.RemoteDNS.Should().BeEqualTo("https://dns.quad9.net/dns-query");
        await item.BootstrapDNS.Should().BeEqualTo("https://9.9.9.9/dns-query");
        await item.DirectDNS.Should().BeEqualTo(item.BootstrapDNS);
    }

    [Test]
    public async Task BuiltInPresets_KeepPlainResolversOutOfBootstrap()
    {
        foreach (var address in Global.DomainPureIPDNSAddress)
        {
            var uri = new Uri(address);
            await uri.Scheme.Should().BeEqualTo("https");
            await IPAddress.TryParse(uri.Host, out _).Should().BeTrue();
        }
        await Global.DomainDNS4PreResolveAddress.SequenceEqual(["", .. Global.DomainPureIPDNSAddress]).Should().BeTrue();
        await Global.DomainDirectDNSAddress.Should().Contain("9.9.9.9");
        await Global.DomainDirectDNSAddress.Take(Global.DomainPureIPDNSAddress.Count)
            .SequenceEqual(Global.DomainPureIPDNSAddress).Should().BeTrue();
        foreach (var address in Global.DomainDirectDNSAddress.Skip(Global.DomainPureIPDNSAddress.Count))
        {
            await (address == "localhost" || IPAddress.TryParse(address, out _)).Should().BeTrue();
        }

        // The Control D plain DNS addresses do not have valid HTTPS certificates.
        await Global.DomainPureIPDNSAddress.Should().Contain("https://76.76.2.11/p2");
        await Global.DomainPureIPDNSAddress.Should().Contain("https://76.76.2.11/family");
    }
}
