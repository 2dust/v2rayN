namespace ServiceLib.Tests.Fmt;

public class TuicFmtTests
{
    // TUIC has no official URI scheme. The first case is what v2rayN itself exported before it
    // settled on "allow_insecure".
    [Test]
    [Arguments("insecure=1&allowInsecure=1")]
    [Arguments("insecure=1")]
    [Arguments("allowInsecure=1")]
    [Arguments("allow_insecure=1")]
    public async Task ResolveConfig_WithAnyInsecureSpelling_ShouldAllowInsecure(string flag)
    {
        var shareUri = $"tuic://user%3Apass@tuic.example:8443?alpn=h3&{flag}&congestion_control=bbr#demo";

        var resolved = FmtHandler.ResolveConfig(shareUri, out var msg);

        await resolved.Should().NotBeNull().Because($"uri: {shareUri}, msg: {msg}");
        await resolved!.ConfigType.Should().BeEqualTo(EConfigType.TUIC);
        await resolved.GetAllowInsecure().Should().BeTrue();
    }

    [Test]
    [Arguments("")]
    [Arguments("&insecure=0&allowInsecure=0")]
    [Arguments("&allow_insecure=0")]
    public async Task ResolveConfig_WithoutInsecureFlag_ShouldNotAllowInsecure(string flag)
    {
        var shareUri = $"tuic://user%3Apass@tuic.example:8443?alpn=h3{flag}";

        var resolved = FmtHandler.ResolveConfig(shareUri, out var msg);

        await resolved.Should().NotBeNull().Because($"uri: {shareUri}, msg: {msg}");
        await resolved!.GetAllowInsecure().Should().BeFalse();
    }
}
