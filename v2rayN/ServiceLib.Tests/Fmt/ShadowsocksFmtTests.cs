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

    [Test]
    [Arguments("v2ray-plugin", "mode=websocket;host=cdn.example.com;path=/ws;tls;mux=0")]
    [Arguments("v2ray-plugin", "tls;host=cdn.example.com")]
    [Arguments("obfs-local", "obfs=http;obfs-host=www.example.com")]
    [Arguments("simple-obfs", "obfs=http;obfs-host=www.example.com")]
    public async Task ResolveSip008_Plugin_ShouldMatchSip002Link(string plugin, string pluginOpts)
    {
        var expected = FmtHandler.ResolveConfig(
            $"ss://aes-256-gcm:example@example.com:8388?plugin={Uri.EscapeDataString($"{plugin};{pluginOpts}")}", out _);

        var resolved = ShadowsocksFmt.ResolveSip008($"[{CreateSip008Server(plugin, $"\"{pluginOpts}\"")}]");

        await expected.Should().NotBeNull();
        await resolved.Should().NotBeNull();
        await resolved!.Should().HaveCount(1);
        await resolved[0].Network.Should().BeEqualTo(expected!.Network);
        await resolved[0].StreamSecurity.Should().BeEqualTo(expected.StreamSecurity);
        await resolved[0].Sni.Should().BeEqualTo(expected.Sni);
        await resolved[0].GetTransportExtra().Should().BeEqualTo(expected.GetTransportExtra());
        await resolved[0].GetTransportExtra().Host.Should().NotBeEmpty();
    }

    [Test]
    [Arguments("\"\"")]
    [Arguments("null")]
    [Arguments("[]")]
    public async Task ResolveSip008_NoPlugin_ShouldImportPlainServer(string pluginOptsJson)
    {
        var resolved = ShadowsocksFmt.ResolveSip008($"[{CreateSip008Server("", pluginOptsJson)}]");

        await resolved.Should().NotBeNull();
        await resolved!.Should().HaveCount(1);
        await resolved[0].Network.IsNullOrEmpty().Should().BeTrue();
    }

    // An ss:// link with plugin mux enabled is rejected, so the same SIP008 server is skipped.
    [Test]
    public async Task ResolveSip008_PluginWithMux_ShouldSkipOnlyThatServer()
    {
        var muxServer = CreateSip008Server("v2ray-plugin", "\"host=mux.example.com;mux=4\"");
        var server = CreateSip008Server("v2ray-plugin", "\"host=cdn.example.com;mux=0\"");

        var resolved = ShadowsocksFmt.ResolveSip008($"[{muxServer}, {server}]");

        await resolved.Should().NotBeNull();
        await resolved!.Should().HaveCount(1);
        await resolved[0].GetTransportExtra().Host.Should().BeEqualTo("cdn.example.com");
    }

    private static string CreateSip008Server(string plugin, string pluginOptsJson)
    {
        return $$"""
            {
                "remarks": "SIP008 server",
                "server": "example.com",
                "server_port": 8388,
                "password": "example",
                "method": "aes-256-gcm",
                "plugin": "{{plugin}}",
                "plugin_opts": {{pluginOptsJson}}
            }
            """;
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
}
