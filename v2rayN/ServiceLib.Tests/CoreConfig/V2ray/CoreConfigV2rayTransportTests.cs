namespace ServiceLib.Tests.CoreConfig.V2ray;

public class CoreConfigV2rayTransportTests : CoreConfigV2rayServiceTestsBase
{
    [Test]
    [Arguments("demo-seed", "srtp", 2)]
    [Arguments(null, "srtp", 2)]
    [Arguments("demo-seed", "none", 1)]
    [Arguments(null, "none", 1)]
    public async Task GenerateClientConfigContent_KcpHeader_ShouldPreserveInnerMask(string? seed, string header, int expectedCount)
    {
        var config = CoreConfigTestFactory.CreateConfig(ECoreType.Xray);
        CoreConfigTestFactory.BindAppManagerConfig(config);
        var node = CoreConfigTestFactory.CreateVmessNode(ECoreType.Xray);
        node.Network = nameof(ETransport.kcp);
        node.SetTransportExtra(new TransportExtraItem { KcpSeed = seed, KcpHeaderType = header });
        var context = CoreConfigTestFactory.CreateContext(config, node, ECoreType.Xray);

        var result = new CoreConfigV2rayService(context).GenerateClientConfigContent();

        await result.Success.Should().BeTrue();
        var generatedConfig = JsonNode.Parse(result.Data!.ToString()!)!;
        var proxy = generatedConfig["outbounds"]!.AsArray()
            .First(outbound => outbound!["tag"]!.GetValue<string>() == Global.ProxyTag)!;
        var masks = proxy["streamSettings"]!["finalmask"]!["udp"]!.AsArray();
        await masks.Count.Should().BeEqualTo(expectedCount);
        await masks[0]!["type"]!.GetValue<string>().Should().BeEqualTo("mkcp-legacy");
        await (masks[0]!["settings"]?["value"]?.GetValue<string>()).Should().BeEqualTo(seed);
        await (masks[0]!["settings"]?["header"]?.GetValue<string>()).Should().BeNull();
        if (expectedCount == 2)
        {
            await masks[1]!["type"]!.GetValue<string>().Should().BeEqualTo("mkcp-legacy");
            await masks[1]!["settings"]!["header"]!.GetValue<string>().Should().BeEqualTo(header);
        }
    }

    [Test]
    [Arguments(null)]
    [Arguments("")]
    [Arguments("AGH+DQBdAAAgACBAi73MnT3WWXWj4M9MUiTygpjSPUfM/Rj3Iasve4uFQAAkAAEAAQABAAIAAQADAAIAAQACAAIAAgADAAMAAQADAAIAAwADAA5vdXRlci5lY2gudGVzdAAA")]
    [Arguments("https://dns.example.com/dns-query")]
    [Arguments("udp://127.0.0.1:5353")]
    [Arguments("ech.example.com+https://dns.example.com/dns-query")]
    public async Task GenerateClientConfigContent_Tls_ShouldPreserveEchConfigWithoutLegacyQueryOption(string? echConfigList)
    {
        var config = CoreConfigTestFactory.CreateConfig(ECoreType.Xray);
        CoreConfigTestFactory.BindAppManagerConfig(config);
        var node = CoreConfigTestFactory.CreateVmessNode(ECoreType.Xray);
        node.StreamSecurity = Global.StreamSecurity;
        node.Sni = "ech.example.com";
        node.EchConfigList = echConfigList;
        var context = CoreConfigTestFactory.CreateContext(config, node, ECoreType.Xray);

        var result = new CoreConfigV2rayService(context).GenerateClientConfigContent();

        await result.Success.Should().BeTrue();
        var generatedConfig = JsonNode.Parse(result.Data!.ToString()!)!;
        var proxy = generatedConfig["outbounds"]!.AsArray()
            .First(outbound => outbound!["tag"]!.GetValue<string>() == Global.ProxyTag)!;
        var tls = proxy["streamSettings"]!["tlsSettings"]!.AsObject();

        await tls["serverName"]!.GetValue<string>().Should().BeEqualTo("ech.example.com");
        if (string.IsNullOrEmpty(echConfigList))
        {
            await tls.ContainsKey("echConfigList").Should().BeFalse();
        }
        else
        {
            await tls["echConfigList"]!.GetValue<string>().Should().BeEqualTo(echConfigList);
        }
        await tls.ContainsKey("echForceQuery").Should().BeFalse();
    }

    [Test]
    public async Task GenerateClientConfigContent_RawHttpHeader_ShouldEmitRequestWithHostAndPath()
    {
        var config = CoreConfigTestFactory.CreateConfig(ECoreType.Xray);
        CoreConfigTestFactory.BindAppManagerConfig(config);
        var node = CoreConfigTestFactory.CreateVmessNode(ECoreType.Xray);
        node.SetTransportExtra(new TransportExtraItem
        {
            RawHeaderType = Global.RawHeaderHttp,
            Host = "a.example.com,b.example.com",
            Path = "/p1,/p2",
        });
        var context = CoreConfigTestFactory.CreateContext(config, node, ECoreType.Xray);

        var result = new CoreConfigV2rayService(context).GenerateClientConfigContent();

        await result.Success.Should().BeTrue();
        var generatedConfig = JsonNode.Parse(result.Data!.ToString()!)!;
        var proxy = generatedConfig["outbounds"]!.AsArray()
            .First(outbound => outbound!["tag"]!.GetValue<string>() == Global.ProxyTag)!;
        var header = proxy["streamSettings"]!["rawSettings"]!["header"]!;
        await header["type"]!.GetValue<string>().Should().BeEqualTo(Global.RawHeaderHttp);

        var request = header["request"];
        await request.Should().NotBeNull();
        var hosts = request!["headers"]!["Host"]!.AsArray().Select(h => h!.GetValue<string>()).ToList();
        var paths = request["path"]!.AsArray().Select(p => p!.GetValue<string>()).ToList();
        await hosts.Order(StringComparer.Ordinal).SequenceEqual(["a.example.com", "b.example.com"], StringComparer.Ordinal).Should().BeTrue();
        await paths.Order(StringComparer.Ordinal).SequenceEqual(["/p1", "/p2"], StringComparer.Ordinal).Should().BeTrue();
    }

    [Test]
    public async Task GenerateClientConfigContent_RealityFragment_ShouldUsePacketRangeOnlyForReality()
    {
        static ProfileItem CreateVlessNode(string indexId, string streamSecurity)
        {
            var node = new ProfileItem
            {
                IndexId = indexId,
                ConfigType = EConfigType.VLESS,
                CoreType = ECoreType.Xray,
                Remarks = indexId,
                Address = "example.com",
                Port = 443,
                Password = "01234567-89ab-cdef-0123-456789abcdef",
                Network = nameof(ETransport.raw),
                StreamSecurity = streamSecurity,
                PublicKey = "test-public-key",
                Sni = "example.com",
                Fingerprint = "chrome",
            };
            node.SetProtocolExtra(new ProtocolExtraItem { VlessEncryption = Global.None });
            node.SetTransportExtra(new TransportExtraItem { RawHeaderType = Global.None });
            return node;
        }

        static string GetFragmentPackets(Outbounds4Ray outbound)
        {
            var finalmask = JsonUtils.ParseJson(JsonUtils.Serialize(outbound.streamSettings!.finalmask));
            return finalmask!["tcp"]![0]!["settings"]!["packets"]!.GetValue<string>();
        }

        var config = CoreConfigTestFactory.CreateConfig(ECoreType.Xray);
        config.CoreBasicItem.EnableFragment = true;
        CoreConfigTestFactory.BindAppManagerConfig(config);

        var tlsNode = CreateVlessNode("tls-node", Global.StreamSecurity);
        var realityNode = CreateVlessNode("reality-node", Global.StreamSecurityReality);
        var group = CoreConfigTestFactory.CreatePolicyGroupNode(ECoreType.Xray, "group", "group",
            [tlsNode.IndexId, realityNode.IndexId]);
        var context = CoreConfigTestFactory.CreateContext(config, group, ECoreType.Xray);
        context.AllProxiesMap[tlsNode.IndexId] = tlsNode;
        context.AllProxiesMap[realityNode.IndexId] = realityNode;
        context.AllProxiesMap[group.IndexId] = group;

        var result = new CoreConfigV2rayService(context).GenerateClientConfigContent();

        await result.Success.Should().BeTrue();
        var cfg = JsonUtils.Deserialize<V2rayConfig>(result.Data!.ToString())!;
        var tlsOutbound = cfg.outbounds.Single(o => o.streamSettings?.security == Global.StreamSecurity);
        var realityOutbound = cfg.outbounds.Single(o => o.streamSettings?.security == Global.StreamSecurityReality);

        await GetFragmentPackets(tlsOutbound).Should().BeEqualTo("tlshello");
        await GetFragmentPackets(realityOutbound).Should().BeEqualTo("1-3");
    }

    [Test]
    public async Task GenerateClientConfigContent_HttpOutbound_ShouldEmitHeadersInSettings()
    {
        var config = CoreConfigTestFactory.CreateConfig(ECoreType.Xray);
        CoreConfigTestFactory.BindAppManagerConfig(config);
        var node = CoreConfigTestFactory.CreateHttpNode(ECoreType.Xray);
        node.SetProtocolExtra(node.GetProtocolExtra() with
        {
            HttpHeaders = "{\"User-Agent\":\"v2rayN\",\"Set-Cookie\":[\"a=1\",\"b=2\"]}",
        });
        var context = CoreConfigTestFactory.CreateContext(config, node, ECoreType.Xray);

        var result = new CoreConfigV2rayService(context).GenerateClientConfigContent();

        await result.Success.Should().BeTrue();
        var cfg = JsonUtils.Deserialize<V2rayConfig>(result.Data!.ToString())!;
        var outbound = cfg.outbounds.First(o => o.tag == Global.ProxyTag && o.protocol == "http");

        await outbound.settings.address!.ToString().Should().BeEqualTo("proxy.example.com");
        await outbound.settings.port.Should().BeEqualTo(8080);
        await outbound.settings.user.Should().BeEqualTo("user");
        await outbound.settings.pass.Should().BeEqualTo("pass");
        await outbound.settings.level.Should().BeEqualTo(1);
        await outbound.settings.headers.Should().NotBeNull();
        var headers = JsonUtils.ParseJson(outbound.settings.headers!.ToString());
        await headers["User-Agent"]!.GetValue<string>().Should().BeEqualTo("v2rayN");
        await headers["Set-Cookie"]!.AsArray()
            .Select(item => item!.GetValue<string>())
            .Order(StringComparer.Ordinal).SequenceEqual(["a=1", "b=2"])
            .Should().BeTrue();
    }
}
