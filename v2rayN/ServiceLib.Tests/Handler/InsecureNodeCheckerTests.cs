namespace ServiceLib.Tests.Handler;

public class InsecureNodeCheckerTests
{
    [Test]
    [Arguments("8.8.8.8", true)]
    [Arguments("example.com", true)]
    [Arguments("2001:4860:4860::8888", true)]
    [Arguments("[2001:4860:4860::8888]", true)]
    [Arguments("::ffff:8.8.8.8", true)]
    [Arguments("10.0.0.1", false)]
    [Arguments("172.16.0.1", false)]
    [Arguments("172.32.0.1", true)]
    [Arguments("192.168.1.1", false)]
    [Arguments("127.0.0.1", false)]
    [Arguments("169.254.1.2", false)]
    [Arguments("::1", false)]
    [Arguments("fd00::1", false)]
    [Arguments("::ffff:192.168.1.1", false)]
    [Arguments("::ffff:169.254.1.1", false)]
    [Arguments("9.255.255.255", true)]
    [Arguments("10.255.255.255", false)]
    [Arguments("11.0.0.0", true)]
    [Arguments("172.15.255.255", true)]
    [Arguments("172.16.0.0", false)]
    [Arguments("172.31.255.255", false)]
    [Arguments("192.167.255.255", true)]
    [Arguments("192.168.0.0", false)]
    [Arguments("192.168.255.255", false)]
    [Arguments("192.169.0.0", true)]
    [Arguments("169.253.255.255", true)]
    [Arguments("169.254.0.0", false)]
    [Arguments("169.254.255.255", false)]
    [Arguments("169.255.0.0", true)]
    [Arguments("::ffff:127.0.0.1", false)]
    [Arguments("::ffff:172.32.0.1", true)]
    [Arguments("[::ffff:10.0.0.1]", false)]
    [Arguments("fbff::1", true)]
    [Arguments("fc00::1", false)]
    [Arguments("fdff:ffff::1", false)]
    [Arguments("fe00::1", true)]
    [Arguments("fe7f::1", true)]
    [Arguments("fe80::1", false)]
    [Arguments("febf:ffff::1", false)]
    [Arguments("fec0::1", true)]
    [Arguments("router", false)]
    [Arguments("test", false)]
    [Arguments("server.LOCAL.", false)]
    [Arguments("a.home.arpa", false)]
    [Arguments("example.test", false)]
    [Arguments("example.local.evil", true)]
    [Arguments("notlocal.example.com", true)]
    [Arguments("mylocal", false)]
    [Arguments("  8.8.8.8  ", true)]
    [Arguments("  internal.example  ", false)]
    [Arguments("", false)]
    [Arguments("   ", false)]
    [Arguments("invalid host", false)]
    [Arguments("host name.example.com", false)]
    public async Task IsInsecure_ClassifiesAddresses(string address, bool expected)
    {
        var profile = CreateProfile(EConfigType.VLESS, address);

        await InsecureNodeChecker.IsInsecure(profile, ECoreType.Xray).Should().BeEqualTo(expected);
    }

    [Test]
    [Arguments(EConfigType.VLESS, ECoreType.Xray, "", "none", true)]
    [Arguments(EConfigType.VLESS, ECoreType.Xray, "none", "", true)]
    [Arguments(EConfigType.VLESS, ECoreType.Xray, "tls", "none", false)]
    [Arguments(EConfigType.VLESS, ECoreType.Xray, "reality", "none", false)]
    [Arguments(EConfigType.VLESS, ECoreType.Xray, "invalid", "none", true)]
    [Arguments(EConfigType.VLESS, ECoreType.Xray, "TLS", "none", true)]
    [Arguments(EConfigType.VLESS, ECoreType.Xray, "reality ", "none", true)]
    [Arguments(EConfigType.VLESS, ECoreType.Xray, "", null, true)]
    [Arguments(EConfigType.VLESS, ECoreType.Xray, "", "mlkem768x25519plus.native.0rtt.AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA", false)]
    [Arguments(EConfigType.VLESS, ECoreType.Xray, "invalid", "encryption", false)]
    [Arguments(EConfigType.Trojan, ECoreType.Xray, "none", "none", true)]
    [Arguments(EConfigType.Trojan, ECoreType.Xray, "", "encryption", true)]
    [Arguments(EConfigType.Trojan, ECoreType.Xray, "invalid", "none", true)]
    [Arguments(EConfigType.Trojan, ECoreType.Xray, "tls", "none", false)]
    [Arguments(EConfigType.Trojan, ECoreType.Xray, "reality", "none", false)]
    [Arguments(EConfigType.VMess, ECoreType.Xray, "", "none", false)]
    [Arguments(EConfigType.Shadowsocks, ECoreType.Xray, "", "none", false)]
    [Arguments(EConfigType.Custom, ECoreType.Xray, "", "none", false)]
    [Arguments(EConfigType.Outbound, ECoreType.Xray, "", "none", false)]
    [Arguments(EConfigType.PolicyGroup, ECoreType.Xray, "", "none", false)]
    [Arguments(EConfigType.ProxyChain, ECoreType.Xray, "", "none", false)]
    [Arguments(EConfigType.VLESS, ECoreType.sing_box, "", "none", false)]
    [Arguments(EConfigType.Trojan, ECoreType.sing_box, "none", "none", false)]
    [Arguments(EConfigType.VLESS, ECoreType.v2fly, "", "none", false)]
    [Arguments(EConfigType.VLESS, ECoreType.mihomo, "", "none", false)]
    public async Task IsInsecure_RespectsProtocolCoreAndSecurity(
        EConfigType type, ECoreType core, string security, string? encryption, bool expected)
    {
        var profile = CreateProfile(type, "8.8.8.8");
        profile.StreamSecurity = security;
        profile.SetProtocolExtra(new ProtocolExtraItem { VlessEncryption = encryption });

        await InsecureNodeChecker.IsInsecure(profile, core).Should().BeEqualTo(expected);
    }

    [Test]
    [Arguments("lan")]
    [Arguments("localdomain")]
    [Arguments("example")]
    [Arguments("invalid")]
    [Arguments("localhost")]
    [Arguments("test")]
    [Arguments("local")]
    [Arguments("home.arpa")]
    [Arguments("internal")]
    public async Task IsInsecure_PrivateDomainSuffixAndSubdomain_AreNotRemoved(string suffix)
    {
        var root = CreateProfile(EConfigType.VLESS, suffix);
        var child = CreateProfile(EConfigType.VLESS, $"host.{suffix.ToUpperInvariant()}.");
        var lookalike = CreateProfile(EConfigType.VLESS, $"host.{suffix}.com");

        await InsecureNodeChecker.IsInsecure(root, ECoreType.Xray).Should().BeFalse();
        await InsecureNodeChecker.IsInsecure(child, ECoreType.Xray).Should().BeFalse();
        await InsecureNodeChecker.IsInsecure(lookalike, ECoreType.Xray).Should().BeTrue();
    }

    [Test]
    [Arguments(EConfigType.VLESS)]
    [Arguments(EConfigType.Trojan)]
    public async Task IsInsecure_PublicAndPrivateAddresses_AreCheckedForBothProtocols(EConfigType type)
    {
        var publicProfile = CreateProfile(type, "8.8.8.8");
        var privateProfile = CreateProfile(type, "192.168.1.1");
        var privateDomain = CreateProfile(type, "server.local");

        await InsecureNodeChecker.IsInsecure(publicProfile, ECoreType.Xray).Should().BeTrue();
        await InsecureNodeChecker.IsInsecure(privateProfile, ECoreType.Xray).Should().BeFalse();
        await InsecureNodeChecker.IsInsecure(privateDomain, ECoreType.Xray).Should().BeFalse();
    }

    [Test]
    public async Task IsInsecure_NullAddress_IsNotRemoved()
    {
        var profile = CreateProfile(EConfigType.VLESS, "8.8.8.8");
        profile.Address = null!;

        await InsecureNodeChecker.IsInsecure(profile, ECoreType.Xray).Should().BeFalse();
    }

    [Test]
    public async Task IsInsecure_NullSecurity_IsTreatedAsNoTransportSecurity()
    {
        var profile = CreateProfile(EConfigType.VLESS, "8.8.8.8");
        profile.StreamSecurity = null!;

        await InsecureNodeChecker.IsInsecure(profile, ECoreType.Xray).Should().BeTrue();
    }

    private static ProfileItem CreateProfile(EConfigType type, string address)
    {
        return new ProfileItem { ConfigType = type, Address = address };
    }
}
