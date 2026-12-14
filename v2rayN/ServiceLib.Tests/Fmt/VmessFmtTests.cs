namespace ServiceLib.Tests.Fmt;

public class VmessFmtTests
{
    private const string Id = "99c80931-f3f1-4f84-bffd-6eed6030f53d";

    // The VMess examples of the share link standard.
    // -- https://github.com/XTLS/Xray-core/discussions/716
    [Test]
    [Arguments("vmess://99c80931-f3f1-4f84-bffd-6eed6030f53d@qv2ray.net:31415?encryption=none#VMessTCPNaked", "none", "")]
    [Arguments("vmess://f08a563a-674d-4ffb-9f02-89d28aec96c9@qv2ray.net:9265#VMessTCPAuto", "auto", "")]
    [Arguments("vmess://5dc94f3a-ecf0-42d8-ae27-722a68a6456c@qv2ray.net:35897?encryption=aes-128-gcm#VMessTCPAES", "aes-128-gcm", "")]
    [Arguments("vmess://136ca332-f855-4b53-a7cc-d9b8bff1a8d7@qv2ray.net:9323?encryption=none&security=tls#VMessTCPTLSNaked", "none", "tls")]
    [Arguments("vmess://be5459d9-2dc8-4f47-bf4d-8b479fc4069d@qv2ray.net:8462?security=tls#VMessTCPTLS", "auto", "tls")]
    [Arguments("vmess://c7199cd9-964b-4321-9d33-842b6fcec068@qv2ray.net:64338?encryption=none&security=tls&sni=fastgit.org#VMessTCPTLSSNI", "none", "tls")]
    public async Task ResolveConfig_StandardLink_ShouldReadEncryption(string shareUri, string vmessSecurity, string streamSecurity)
    {
        var resolved = FmtHandler.ResolveConfig(shareUri, out var msg);

        await resolved.Should().NotBeNull().Because($"uri: {shareUri}, msg: {msg}");
        await resolved!.ConfigType.Should().BeEqualTo(EConfigType.VMess);
        await resolved.Address.Should().BeEqualTo("qv2ray.net");
        await resolved.GetProtocolExtra().VmessSecurity.Should().BeEqualTo(vmessSecurity);
        await resolved.StreamSecurity.Should().BeEqualTo(streamSecurity);
    }

    // AddVMessServer refuses a security it does not know, which would drop the whole node.
    [Test]
    [Arguments("")]
    [Arguments("aes-256-cfb")]
    [Arguments("AES-128-GCM")]
    public async Task ResolveConfig_StandardLinkWithUnknownEncryption_ShouldFallBackToAuto(string encryption)
    {
        var resolved = FmtHandler.ResolveConfig($"vmess://{Id}@qv2ray.net:31415?encryption={encryption}", out _);

        await resolved.Should().NotBeNull();
        await resolved!.GetProtocolExtra().VmessSecurity.Should().BeEqualTo(Global.DefaultSecurity);
    }

    [Test]
    public async Task GetShareUri_AfterImportingStandardLink_ShouldKeepEncryption()
    {
        var resolved = FmtHandler.ResolveConfig($"vmess://{Id}@qv2ray.net:31415?encryption=chacha20-poly1305", out _);

        var again = FmtHandler.ResolveConfig(FmtHandler.GetShareUri(resolved!)!, out _);

        await again.Should().NotBeNull();
        await again!.GetProtocolExtra().VmessSecurity.Should().BeEqualTo("chacha20-poly1305");
    }
}
