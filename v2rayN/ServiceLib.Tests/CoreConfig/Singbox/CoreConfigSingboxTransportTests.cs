namespace ServiceLib.Tests.CoreConfig.Singbox;

public class CoreConfigSingboxTransportTests : CoreConfigSingboxServiceTestsBase
{
    [Test]
    [Arguments("5-15", "5s", "15s")]
    [Arguments("20-25", "20s", "25s")]
    [Arguments("15", "15s", null)]
    [Arguments("4-10", "30s", null)]
    [Arguments("15-5", "30s", null)]
    public async Task GenerateClientConfigContent_Hysteria2HopInterval_ShouldPreserveRange(string interval, string expected, string? expectedMax)
    {
        var node = Hysteria2Fmt.Resolve("hysteria2://password@example.com:443?mport=20000-50000", out _)!;
        node.CoreType = ECoreType.sing_box;
        node.SetProtocolExtra(node.GetProtocolExtra() with { HopInterval = interval });

        var config = CoreConfigTestFactory.CreateConfig(ECoreType.sing_box);
        config.HysteriaItem.HopInterval = 30;
        CoreConfigTestFactory.BindAppManagerConfig(config);
        var context = CoreConfigTestFactory.CreateContext(config, node, ECoreType.sing_box);

        var result = new CoreConfigSingboxService(context).GenerateClientConfigContent();

        await result.Success.Should().BeTrue().Because($"ret msg: {result.Msg}");
        var cfg = JsonUtils.Deserialize<SingboxConfig>(result.Data!.ToString())!;
        var proxy = cfg.outbounds.First(o => o.tag == Global.ProxyTag);
        await proxy.hop_interval.Should().BeEqualTo(expected);
        await proxy.hop_interval_max.Should().BeEqualTo(expectedMax);
    }

    [Test]
    public async Task GenerateClientConfigContent_Hysteria2Realm_ShouldEmitHttpsServerUrl()
    {
        var shareLink =
            "hysteria2+realm://public@realm.hy2.io/my-realm-id?auth=uuid&stun=turn.cloudflare.com%3A3478&sni=cloudflare.com&pinSHA256=xxx#Realm-Test";
        var node = Hysteria2Fmt.ResolveRealm(shareLink, out _);
        await node.Should().NotBeNull();
        node!.CoreType = ECoreType.sing_box;

        var config = CoreConfigTestFactory.CreateConfig(ECoreType.sing_box);
        config.CoreTypeItem =
        [
            new CoreTypeItem { ConfigType = EConfigType.Hysteria2, CoreType = ECoreType.sing_box }
        ];
        CoreConfigTestFactory.BindAppManagerConfig(config);
        var context = CoreConfigTestFactory.CreateContext(config, node, ECoreType.sing_box);

        var result = new CoreConfigSingboxService(context).GenerateClientConfigContent();

        await result.Success.Should().BeTrue().Because($"ret msg: {result.Msg}");
        var cfg = JsonUtils.Deserialize<SingboxConfig>(result.Data!.ToString())!;
        var proxy = cfg.outbounds.First(o => o.tag == Global.ProxyTag);

        await proxy.type.Should().BeEqualTo("hysteria2");
        await proxy.realm.Should().NotBeNull();
        await proxy.realm!.server_url.Should().StartWith("https://");
        await proxy.realm.server_url.Should().Contain("realm.hy2.io");
        await proxy.realm.token.Should().BeEqualTo("public");
        await proxy.realm.realm_id.Should().BeEqualTo("my-realm-id");
        await proxy.realm.stun_servers.Should().Contain("turn.cloudflare.com:3478");
        await proxy.server.Should().BeNull();
    }

    [Test]
    [Arguments("/ws?ed=2048", "/ws")]
    [Arguments("/ws?ed=2048&key=value", "/ws?key=value")]
    [Arguments("/ws?key=value&ed=2048", "/ws?key=value")]
    [Arguments("/ws?a=1&ed=2048&b=2", "/ws?a=1&b=2")]
    public async Task GenerateClientConfigContent_WsEarlyDataInPath_ShouldKeepRemainingQuery(string path, string expectedPath)
    {
        var config = CoreConfigTestFactory.CreateConfig(ECoreType.sing_box);
        CoreConfigTestFactory.BindAppManagerConfig(config);
        var node = CoreConfigTestFactory.CreateVmessNode(ECoreType.sing_box);
        node.Network = nameof(ETransport.ws);
        node.SetTransportExtra(node.GetTransportExtra() with { Path = path });
        var context = CoreConfigTestFactory.CreateContext(config, node, ECoreType.sing_box);

        var result = new CoreConfigSingboxService(context).GenerateClientConfigContent();

        await result.Success.Should().BeTrue().Because($"ret msg: {result.Msg}");
        var cfg = JsonUtils.Deserialize<SingboxConfig>(result.Data!.ToString())!;
        var transport = cfg.outbounds.First(o => o.tag == Global.ProxyTag).transport;
        await transport.Should().NotBeNull();
        await transport!.max_early_data.Should().BeEqualTo(2048);
        await transport.early_data_header_name.Should().BeEqualTo("Sec-WebSocket-Protocol");
        await transport.path.Should().BeEqualTo(expectedPath);
    }

    [Test]
    [Arguments("ws", "h2,h3", "http/1.1")]
    [Arguments("ws", "h2,http/1.1", "http/1.1")]
    [Arguments("ws", "h2, http/1.1", "http/1.1")]
    [Arguments("ws", " h2, h3 ", "http/1.1")]
    [Arguments("ws", "custom,h2,h3", "custom")]
    [Arguments("grpc", "h2", "h2")]
    public async Task Tls_UsesCompatibleAlpnForWebSocketUpgrade(string network, string alpn, string expected)
    {
        var config = CoreConfigTestFactory.CreateConfig(ECoreType.sing_box);
        CoreConfigTestFactory.BindAppManagerConfig(config);
        var node = CoreConfigTestFactory.CreateVmessNode(ECoreType.sing_box);
        node.Network = network;
        node.StreamSecurity = Global.StreamSecurity;
        node.Alpn = alpn;
        var context = CoreConfigTestFactory.CreateContext(config, node, ECoreType.sing_box);
        var outbound = GenerateConfig(context).outbounds.Single(o => o.tag == Global.ProxyTag);
        await outbound.tls!.alpn!.Single().Should().BeEqualTo(expected);
        await node.Alpn.Should().BeEqualTo(alpn);
    }
}
