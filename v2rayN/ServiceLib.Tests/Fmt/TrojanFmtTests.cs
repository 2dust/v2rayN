namespace ServiceLib.Tests.Fmt;

public class TrojanFmtTests
{
    // "节点端口。省略时默认为 443。" (the port defaults to 443 when omitted)
    // -- https://github.com/p4gefau1t/trojan-go/blob/master/docs/content/developer/url.md
    [Test]
    [Arguments("trojan://letmein@example.com")]
    [Arguments("trojan://letmein@example.com/")]
    [Arguments("trojan://letmein@example.com:/")]
    [Arguments("trojan://letmein@example.com?security=tls&sni=real.example.com#demo")]
    public async Task ResolveConfig_WithoutPort_ShouldDefaultTo443(string shareUri)
    {
        var resolved = FmtHandler.ResolveConfig(shareUri, out var msg);

        await resolved.Should().NotBeNull().Because($"uri: {shareUri}, msg: {msg}");
        await resolved!.ConfigType.Should().BeEqualTo(EConfigType.Trojan);
        await resolved.Address.Should().BeEqualTo("example.com");
        await resolved.Port.Should().BeEqualTo(443);
        await resolved.Password.Should().BeEqualTo("letmein");
        await resolved.IsValid().Should().BeTrue();
    }

    [Test]
    public async Task ResolveConfig_WithExplicitPort_ShouldKeepIt()
    {
        const string shareUri = "trojan://letmein@[2001:db8::1]:8443?sni=real.example.com";

        var resolved = FmtHandler.ResolveConfig(shareUri, out var msg);

        await resolved.Should().NotBeNull().Because($"uri: {shareUri}, msg: {msg}");
        await resolved!.Address.Should().BeEqualTo("2001:db8::1");
        await resolved.Port.Should().BeEqualTo(8443);
    }

    [Test]
    public async Task ResolveConfig_WithExplicitZeroPort_ShouldNotApplyTheDefault()
    {
        var resolved = FmtHandler.ResolveConfig("trojan://letmein@example.com:0", out _);

        await resolved.Should().NotBeNull();
        await resolved!.Port.Should().BeEqualTo(0);
        await resolved.IsValid().Should().BeFalse();
    }
}
