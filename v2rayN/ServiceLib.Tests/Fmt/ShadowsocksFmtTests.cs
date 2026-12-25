namespace ServiceLib.Tests.Fmt;

public class ShadowsocksFmtTests
{
    [Test]
    [Arguments("8388", true)]
    [Arguments("\"8388\"", true)]
    [Arguments("8388", false)]
    [Arguments("\"8388\"", false)]
    public async Task ResolveSip008_ObjectAndArrayDocuments_ShouldPreserveServerFields(string port, bool useObject)
    {
        var server = $$"""
            {
                "id": "27b8a625-4f4b-4428-9f0f-8a2317db7c79",
                "remarks": "SIP008 server",
                "server": "example.com",
                "server_port": {{port}},
                "password": "example",
                "method": "chacha20-ietf-poly1305"
            }
            """;
        var document = useObject
            ? $$"""{"version": 1, "servers": [{{server}}]}"""
            : $"[{server}]";

        var resolved = ShadowsocksFmt.ResolveSip008(document);

        await resolved.Should().NotBeNull();
        await resolved!.Should().HaveCount(1);
        await resolved[0].Remarks.Should().BeEqualTo("SIP008 server");
        await resolved[0].Address.Should().BeEqualTo("example.com");
        await resolved[0].Port.Should().BeEqualTo(8388);
        await resolved[0].Password.Should().BeEqualTo("example");
        await resolved[0].GetProtocolExtra().SsMethod.Should().BeEqualTo("chacha20-ietf-poly1305");
    }

    // SIP002 user info that is not base64 is "method:password", percent-encoded once.
    [Test]
    [Arguments("ss://2022-blake3-aes-128-gcm:p%2541ss@1.2.3.4:8388#demo", "p%41ss")]
    [Arguments("ss://2022-blake3-aes-128-gcm:p%25ss@1.2.3.4:8388#demo", "p%ss")]
    [Arguments("ss://2022-blake3-aes-128-gcm:a%3Ab%2Fc%2B%3D@1.2.3.4:8388#demo", "a:b/c+=")]
    public async Task ResolveConfig_PlainUserInfo_ShouldDecodePasswordOnce(string shareUri, string password)
    {
        var resolved = FmtHandler.ResolveConfig(shareUri, out var msg);

        await resolved.Should().NotBeNull().Because($"uri: {shareUri}, msg: {msg}");
        await resolved!.ConfigType.Should().BeEqualTo(EConfigType.Shadowsocks);
        await resolved.GetProtocolExtra().SsMethod.Should().BeEqualTo("2022-blake3-aes-128-gcm");
        await resolved.Password.Should().BeEqualTo(password);
    }

    // A SIP002 link has a literal '@' between the user info and the host, so its base64 user
    // info is not a legacy ss://base64(method:password@host:port) body, even when the password
    // itself holds an '@' and ends in ':<digits>'.
    [Test]
    public async Task ResolveConfig_Sip002PasswordWithAtSign_ShouldKeepLinkHost()
    {
        // base64("aes-256-gcm:P@ssw0rd:2024")
        const string shareUri = "ss://YWVzLTI1Ni1nY206UEBzc3cwcmQ6MjAyNA@ss.example:8388#demo";

        var resolved = FmtHandler.ResolveConfig(shareUri, out var msg);

        await resolved.Should().NotBeNull().Because($"uri: {shareUri}, msg: {msg}");
        await resolved!.Address.Should().BeEqualTo("ss.example");
        await resolved.Port.Should().BeEqualTo(8388);
        await resolved.Password.Should().BeEqualTo("P@ssw0rd:2024");
        await resolved.GetProtocolExtra().SsMethod.Should().BeEqualTo("aes-256-gcm");
        await resolved.Remarks.Should().BeEqualTo("demo");
    }

    [Test]
    public async Task GetShareUriAndResolveConfig_PasswordWithAtSign_ShouldRoundTrip()
    {
        var source = new ProfileItem
        {
            ConfigType = EConfigType.Shadowsocks,
            Remarks = "ss demo",
            Address = "ss.example",
            Port = 8388,
            Password = "P@ssw0rd:2024",
            Network = nameof(ETransport.raw),
            StreamSecurity = string.Empty,
        };
        source.SetProtocolExtra(new ProtocolExtraItem { SsMethod = "aes-256-gcm", });
        source.SetTransportExtra(new TransportExtraItem { RawHeaderType = Global.None, });

        var uri = FmtHandler.GetShareUri(source);
        var resolved = FmtHandler.ResolveConfig(uri!, out var msg);

        await resolved.Should().NotBeNull().Because($"uri: {uri}, msg: {msg}");
        await resolved!.Address.Should().BeEqualTo(source.Address);
        await resolved.Port.Should().BeEqualTo(source.Port);
        await resolved.Password.Should().BeEqualTo(source.Password);
    }

    [Test]
    public async Task ResolveConfig_LegacyBase64Link_ShouldResolve()
    {
        // base64("aes-256-gcm:pass@1.2.3.4:8388")
        const string shareUri = "ss://YWVzLTI1Ni1nY206cGFzc0AxLjIuMy40OjgzODg=#legacy";

        var resolved = FmtHandler.ResolveConfig(shareUri, out var msg);

        await resolved.Should().NotBeNull().Because($"uri: {shareUri}, msg: {msg}");
        await resolved!.Address.Should().BeEqualTo("1.2.3.4");
        await resolved.Port.Should().BeEqualTo(8388);
        await resolved.Password.Should().BeEqualTo("pass");
        await resolved.GetProtocolExtra().SsMethod.Should().BeEqualTo("aes-256-gcm");
        await resolved.Remarks.Should().BeEqualTo("legacy");
    }
}
