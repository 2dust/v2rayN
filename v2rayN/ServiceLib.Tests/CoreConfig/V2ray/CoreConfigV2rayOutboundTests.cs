namespace ServiceLib.Tests.CoreConfig.V2ray;

public class CoreConfigV2rayOutboundTests : CoreConfigV2rayServiceTestsBase
{
    [Test]
    public async Task GenerateClientConfigContent_ShouldGenerateBasicProxyConfig()
    {
        var config = CoreConfigTestFactory.CreateConfig(ECoreType.Xray);
        CoreConfigTestFactory.BindAppManagerConfig(config);
        var node = CoreConfigTestFactory.CreateVmessNode(ECoreType.Xray);
        var context = CoreConfigTestFactory.CreateContext(config, node, ECoreType.Xray);

        var result = new CoreConfigV2rayService(context).GenerateClientConfigContent();

        await result.Success.Should().BeTrue();
        await result.Data.Should().NotBeNull();

        var v2rayConfig = JsonUtils.Deserialize<V2rayConfig>(result.Data!.ToString());
        await v2rayConfig.Should().NotBeNull();
        await v2rayConfig!.outbounds.Should().Contain(o => o.tag == Global.ProxyTag && o.protocol == "vmess");
        await v2rayConfig.inbounds.Should().Contain(i => i.protocol == nameof(EInboundProtocol.mixed));
    }

    [Test]
    public async Task GenerateClientConfigContent_PolicyGroup_ShouldExpandChildrenAndBuildBalancer()
    {
        var config = CoreConfigTestFactory.CreateConfig(ECoreType.Xray);
        CoreConfigTestFactory.BindAppManagerConfig(config);

        var n1 = CoreConfigTestFactory.CreateSocksNode(ECoreType.Xray, "n1", "node-1");
        var n2 = CoreConfigTestFactory.CreateSocksNode(ECoreType.Xray, "n2", "node-2");
        var group = CoreConfigTestFactory.CreatePolicyGroupNode(ECoreType.Xray, "g1", "group",
            [n1.IndexId, n2.IndexId]);

        var context = CoreConfigTestFactory.CreateContext(config, group, ECoreType.Xray);
        context.AllProxiesMap[n1.IndexId] = n1;
        context.AllProxiesMap[n2.IndexId] = n2;
        context.AllProxiesMap[group.IndexId] = group;

        var result = new CoreConfigV2rayService(context).GenerateClientConfigContent();

        await result.Success.Should().BeTrue();
        var cfg = JsonUtils.Deserialize<V2rayConfig>(result.Data!.ToString())!;

        await cfg.outbounds.Should().Contain(o => o.tag.StartsWith("proxy-1-", StringComparison.Ordinal));
        await cfg.outbounds.Should().Contain(o => o.tag.StartsWith("proxy-2-", StringComparison.Ordinal));
        await cfg.routing.balancers.Should().NotBeNull();
        await cfg.routing.balancers!.Should().Contain(b => b.tag == Global.ProxyTag + Global.BalancerTagSuffix);
    }

    [Test]
    public async Task GenerateClientConfigContent_ProxyChain_ShouldBuildDialerProxyChain()
    {
        var config = CoreConfigTestFactory.CreateConfig(ECoreType.Xray);
        CoreConfigTestFactory.BindAppManagerConfig(config);

        var n1 = CoreConfigTestFactory.CreateSocksNode(ECoreType.Xray, "n1", "node-1");
        var n2 = CoreConfigTestFactory.CreateSocksNode(ECoreType.Xray, "n2", "node-2");
        var chain = CoreConfigTestFactory.CreateProxyChainNode(ECoreType.Xray, "c1", "chain", [n1.IndexId, n2.IndexId]);

        var context = CoreConfigTestFactory.CreateContext(config, chain, ECoreType.Xray);
        context.AllProxiesMap[n1.IndexId] = n1;
        context.AllProxiesMap[n2.IndexId] = n2;
        context.AllProxiesMap[chain.IndexId] = chain;

        var result = new CoreConfigV2rayService(context).GenerateClientConfigContent();

        await result.Success.Should().BeTrue();
        var cfg = JsonUtils.Deserialize<V2rayConfig>(result.Data!.ToString())!;

        await cfg.outbounds.Should().Contain(o => o.tag.StartsWith("chain-proxy-1-", StringComparison.Ordinal));
        var hasDialerChain = cfg.outbounds.Any(o =>
            o.tag == Global.ProxyTag
            && o.streamSettings is not null
            && o.streamSettings.sockopt is not null
            && (o.streamSettings.sockopt.dialerProxy ?? string.Empty).StartsWith("chain-proxy-1-",
                StringComparison.Ordinal));
        await hasDialerChain.Should().BeTrue();
    }

    [Test]
    public async Task GenerateClientConfigContent_PolicyGroupWithProxyChain_ShouldBuildCombinedOutbounds()
    {
        var config = CoreConfigTestFactory.CreateConfig(ECoreType.Xray);
        CoreConfigTestFactory.BindAppManagerConfig(config);

        var n1 = CoreConfigTestFactory.CreateSocksNode(ECoreType.Xray, "n1", "node-1");
        var n2 = CoreConfigTestFactory.CreateSocksNode(ECoreType.Xray, "n2", "node-2");
        var n3 = CoreConfigTestFactory.CreateSocksNode(ECoreType.Xray, "n3", "node-3");
        var chain = CoreConfigTestFactory.CreateProxyChainNode(ECoreType.Xray, "c1", "chain", [n1.IndexId, n2.IndexId]);
        var group = CoreConfigTestFactory.CreatePolicyGroupNode(ECoreType.Xray, "g1", "group",
            [chain.IndexId, n3.IndexId]);

        var context = CoreConfigTestFactory.CreateContext(config, group, ECoreType.Xray);
        context.AllProxiesMap[n1.IndexId] = n1;
        context.AllProxiesMap[n2.IndexId] = n2;
        context.AllProxiesMap[n3.IndexId] = n3;
        context.AllProxiesMap[chain.IndexId] = chain;
        context.AllProxiesMap[group.IndexId] = group;

        var result = new CoreConfigV2rayService(context).GenerateClientConfigContent();

        await result.Success.Should().BeTrue();
        var cfg = JsonUtils.Deserialize<V2rayConfig>(result.Data!.ToString())!;

        await cfg.outbounds.Should().Contain(o => o.tag.StartsWith("proxy-1-", StringComparison.Ordinal));
        await cfg.outbounds.Should().Contain(o => o.tag.StartsWith("chain-proxy-1-", StringComparison.Ordinal));
        await cfg.outbounds.Should().Contain(o => o.tag.StartsWith("proxy-2-", StringComparison.Ordinal));
        await cfg.routing.balancers.Should().NotBeNull();
        await cfg.routing.balancers!.Should().Contain(b => b.tag == Global.ProxyTag + Global.BalancerTagSuffix);
    }

    [Test]
    public async Task GenerateClientConfigContent_ProxyChainWithPolicyGroup_ShouldBuildClonedChainBranches()
    {
        var config = CoreConfigTestFactory.CreateConfig(ECoreType.Xray);
        CoreConfigTestFactory.BindAppManagerConfig(config);

        var n1 = CoreConfigTestFactory.CreateSocksNode(ECoreType.Xray, "n1", "node-1");
        var n2 = CoreConfigTestFactory.CreateSocksNode(ECoreType.Xray, "n2", "node-2");
        var n3 = CoreConfigTestFactory.CreateSocksNode(ECoreType.Xray, "n3", "node-3");
        var group = CoreConfigTestFactory.CreatePolicyGroupNode(ECoreType.Xray, "g1", "group",
            [n1.IndexId, n2.IndexId]);
        var chain = CoreConfigTestFactory.CreateProxyChainNode(ECoreType.Xray, "c1", "chain",
            [group.IndexId, n3.IndexId]);

        var context = CoreConfigTestFactory.CreateContext(config, chain, ECoreType.Xray);
        context.AllProxiesMap[n1.IndexId] = n1;
        context.AllProxiesMap[n2.IndexId] = n2;
        context.AllProxiesMap[n3.IndexId] = n3;
        context.AllProxiesMap[group.IndexId] = group;
        context.AllProxiesMap[chain.IndexId] = chain;

        var result = new CoreConfigV2rayService(context).GenerateClientConfigContent();

        await result.Success.Should().BeTrue();
        var cfg = JsonUtils.Deserialize<V2rayConfig>(result.Data!.ToString())!;

        await cfg.outbounds.Should().Contain(o => o.tag.StartsWith("chain-proxy-1-group-1-", StringComparison.Ordinal));
        await cfg.outbounds.Should().Contain(o => o.tag.StartsWith("chain-proxy-1-group-2-", StringComparison.Ordinal));

        var proxyCloneCount = cfg.outbounds.Count(o => o.tag.StartsWith("proxy-clone-", StringComparison.Ordinal));
        await proxyCloneCount.Should().BeEqualTo(2);

        var allCloneDialersPointToGroupBranches = cfg.outbounds
            .Where(o => o.tag.StartsWith("proxy-clone-", StringComparison.Ordinal))
            .All(o => (o.streamSettings?.sockopt?.dialerProxy ?? string.Empty).StartsWith("chain-proxy-1-group-",
                StringComparison.Ordinal));
        await allCloneDialersPointToGroupBranches.Should().BeTrue();

        await cfg.routing.balancers.Should().NotBeNull();
        await cfg.routing.balancers!.Should().Contain(b => b.tag == Global.ProxyTag + Global.BalancerTagSuffix);
    }

    [Test]
    public async Task GenerateClientConfigContent_CustomOutbound_ShouldReplaceWithUserCustomOutboundJson()
    {
        var config = CoreConfigTestFactory.CreateConfig(ECoreType.Xray);
        CoreConfigTestFactory.BindAppManagerConfig(config);

        var customNode = CoreConfigTestFactory.CreateCustomOutboundNode(ECoreType.Xray, "n-custom", "custom-xray");
        var customJsonContent = """
        {
          "protocol": "shadowsocks",
          "settings": {
            "servers": [
              {
                "address": "1.2.3.4",
                "port": 8388,
                "method": "aes-128-gcm",
                "password": "custom_password"
              }
            ]
          }
        }
        """;

        var context = CoreConfigTestFactory.CreateContext(config, customNode, ECoreType.Xray);
        context.CustomOutboundContent[customNode.IndexId] = customJsonContent;

        var result = new CoreConfigV2rayService(context).GenerateClientConfigContent();

        await result.Success.Should().BeTrue().Because($"ret msg: {result.Msg}");
        await result.Data.Should().NotBeNull();

        var cfg = JsonUtils.Deserialize<V2rayConfig>(result.Data!.ToString());
        await cfg.Should().NotBeNull();
        var proxyOutbound = cfg!.outbounds.FirstOrDefault(o => o.tag == Global.ProxyTag);
        await proxyOutbound.Should().NotBeNull();
        await proxyOutbound!.protocol.Should().BeEqualTo("shadowsocks");
    }

    [Test]
    public async Task GenerateClientConfigContent_CustomOutbound_ShouldInheritTargetStrategyFromDnsSettings()
    {
        var config = CoreConfigTestFactory.CreateConfig(ECoreType.Xray);
        config.SimpleDNSItem.Strategy4Proxy = "UseIPv4";
        CoreConfigTestFactory.BindAppManagerConfig(config);

        var customNode = CoreConfigTestFactory.CreateCustomOutboundNode(ECoreType.Xray, "n-custom", "custom-xray");
        var customJsonContent = """
        {
          "protocol": "shadowsocks",
          "settings": {
            "servers": [
              {
                "address": "1.2.3.4",
                "port": 8388,
                "method": "aes-128-gcm",
                "password": "custom_password"
              }
            ]
          }
        }
        """;

        var context = CoreConfigTestFactory.CreateContext(config, customNode, ECoreType.Xray);
        context.CustomOutboundContent[customNode.IndexId] = customJsonContent;

        var result = new CoreConfigV2rayService(context).GenerateClientConfigContent();

        await result.Success.Should().BeTrue().Because($"ret msg: {result.Msg}");
        var generatedConfig = JsonNode.Parse(result.Data!.ToString()!)!;
        var proxy = generatedConfig["outbounds"]!.AsArray()
            .First(outbound => outbound!["tag"]!.GetValue<string>() == Global.ProxyTag)!;

        await proxy["targetStrategy"]?.GetValue<string>().Should().BeEqualTo("UseIPv4");
    }

    [Test]
    public async Task GenerateClientConfigContent_CustomOutbound_ShouldKeepExplicitTargetStrategy()
    {
        var config = CoreConfigTestFactory.CreateConfig(ECoreType.Xray);
        config.SimpleDNSItem.Strategy4Proxy = "UseIPv4";
        CoreConfigTestFactory.BindAppManagerConfig(config);

        var customNode = CoreConfigTestFactory.CreateCustomOutboundNode(ECoreType.Xray, "n-custom", "custom-xray");
        var customJsonContent = """
        {
          "protocol": "shadowsocks",
          "targetStrategy": "AsIs",
          "settings": {
            "servers": [
              {
                "address": "1.2.3.4",
                "port": 8388,
                "method": "aes-128-gcm",
                "password": "custom_password"
              }
            ]
          }
        }
        """;

        var context = CoreConfigTestFactory.CreateContext(config, customNode, ECoreType.Xray);
        context.CustomOutboundContent[customNode.IndexId] = customJsonContent;

        var result = new CoreConfigV2rayService(context).GenerateClientConfigContent();

        await result.Success.Should().BeTrue().Because($"ret msg: {result.Msg}");
        var generatedConfig = JsonNode.Parse(result.Data!.ToString()!)!;
        var proxy = generatedConfig["outbounds"]!.AsArray()
            .First(outbound => outbound!["tag"]!.GetValue<string>() == Global.ProxyTag)!;

        await proxy["targetStrategy"]?.GetValue<string>().Should().BeEqualTo("AsIs");
    }

    [Test]
    public async Task GenerateClientConfigContent_XdriveGoogleDrive_ShouldGenerateValidOutbound()
    {
        var config = CoreConfigTestFactory.CreateConfig(ECoreType.Xray);
        CoreConfigTestFactory.BindAppManagerConfig(config);

        var node = new ProfileItem
        {
            IndexId = "node-xdrive-gdrive",
            ConfigType = EConfigType.VLESS,
            CoreType = ECoreType.Xray,
            Remarks = "xdrive-gdrive",
            Address = "example.com",
            Port = 443,
            Password = Guid.NewGuid().ToString(),
            Network = nameof(ETransport.xdrive),
            MuxEnabled = false,
        };
        node.SetProtocolExtra(new ProtocolExtraItem { VlessEncryption = Global.None });
        node.SetTransportExtra(new TransportExtraItem
        {
            XdriveService = "google-drive",
            XdriveRemoteFolder = "folder-123",
            XdriveSecrets = "id,secret,token",
        });

        var context = CoreConfigTestFactory.CreateContext(config, node, ECoreType.Xray);
        var result = new CoreConfigV2rayService(context).GenerateClientConfigContent();

        await result.Success.Should().BeTrue();
        var generatedConfig = JsonNode.Parse(result.Data!.ToString()!)!;
        var proxy = generatedConfig["outbounds"]!.AsArray()
            .First(outbound => outbound!["tag"]!.GetValue<string>() == Global.ProxyTag)!;

        var streamSettings = proxy["streamSettings"]!;
        await streamSettings["network"]!.GetValue<string>().Should().BeEqualTo("xdrive");

        var xdriveSettings = streamSettings["xdriveSettings"]!;
        await xdriveSettings["service"]!.GetValue<string>().Should().BeEqualTo("google-drive");
        await xdriveSettings["remoteFolder"]!.GetValue<string>().Should().BeEqualTo("folder-123");

        var secrets = xdriveSettings["secrets"]!.AsArray();
        await secrets.Count.Should().BeEqualTo(3);
        await secrets[0]!.GetValue<string>().Should().BeEqualTo("id");
        await secrets[1]!.GetValue<string>().Should().BeEqualTo("secret");
        await secrets[2]!.GetValue<string>().Should().BeEqualTo("token");

        await proxy["mux"]!["enabled"]!.GetValue<bool>().Should().BeTrue();
    }

    [Test]
    public async Task GenerateClientConfigContent_XdriveS3_ShouldGenerateValidOutbound()
    {
        var config = CoreConfigTestFactory.CreateConfig(ECoreType.Xray);
        CoreConfigTestFactory.BindAppManagerConfig(config);

        var node = new ProfileItem
        {
            IndexId = "node-xdrive-s3",
            ConfigType = EConfigType.VLESS,
            CoreType = ECoreType.Xray,
            Remarks = "xdrive-s3",
            Address = "example.com",
            Port = 443,
            Password = Guid.NewGuid().ToString(),
            Network = nameof(ETransport.xdrive),
        };
        node.SetProtocolExtra(new ProtocolExtraItem { VlessEncryption = Global.None });
        node.SetTransportExtra(new TransportExtraItem
        {
            XdriveService = "s3",
            XdriveS3Endpoint = "https://s3.amazonaws.com",
            XdriveS3Bucket = "mybucket",
            XdriveS3PathStyle = false,
        });

        var context = CoreConfigTestFactory.CreateContext(config, node, ECoreType.Xray);
        var result = new CoreConfigV2rayService(context).GenerateClientConfigContent();

        await result.Success.Should().BeTrue();
        var generatedConfig = JsonNode.Parse(result.Data!.ToString()!)!;
        var proxy = generatedConfig["outbounds"]!.AsArray()
            .First(outbound => outbound!["tag"]!.GetValue<string>() == Global.ProxyTag)!;

        var s3 = proxy["streamSettings"]!["xdriveSettings"]!["s3"]!;
        await s3["endpoint"]!.GetValue<string>().Should().BeEqualTo("https://s3.amazonaws.com");
        await s3["bucket"]!.GetValue<string>().Should().BeEqualTo("mybucket");
        await s3["pathStyle"]!.GetValue<bool>().Should().BeFalse();
    }

    [Test]
    public async Task GenerateClientConfigContent_XdriveExtra_ShouldPopulateParameters()
    {
        var config = CoreConfigTestFactory.CreateConfig(ECoreType.Xray);
        CoreConfigTestFactory.BindAppManagerConfig(config);

        var node = new ProfileItem
        {
            IndexId = "node-xdrive-extra",
            ConfigType = EConfigType.VLESS,
            CoreType = ECoreType.Xray,
            Remarks = "xdrive-extra",
            Address = "example.com",
            Port = 443,
            Password = Guid.NewGuid().ToString(),
            Network = nameof(ETransport.xdrive),
        };
        node.SetProtocolExtra(new ProtocolExtraItem { VlessEncryption = Global.None });
        node.SetTransportExtra(new TransportExtraItem
        {
            XdriveService = "onedrive",
            XdriveExtra = """{"segmentBytes":1048576,"flushIntervalMs":500,"pollIntervalMs":200,"maxPollIntervalMs":2000,"eagerWindowMs":1000,"concurrency":4}""",
        });

        var context = CoreConfigTestFactory.CreateContext(config, node, ECoreType.Xray);
        var result = new CoreConfigV2rayService(context).GenerateClientConfigContent();

        await result.Success.Should().BeTrue();
        var generatedConfig = JsonNode.Parse(result.Data!.ToString()!)!;
        var proxy = generatedConfig["outbounds"]!.AsArray()
            .First(outbound => outbound!["tag"]!.GetValue<string>() == Global.ProxyTag)!;

        var xdriveSettings = proxy["streamSettings"]!["xdriveSettings"]!;
        await xdriveSettings["segmentBytes"]!.GetValue<int>().Should().BeEqualTo(1048576);
        await xdriveSettings["flushIntervalMs"]!.GetValue<int>().Should().BeEqualTo(500);
        await xdriveSettings["pollIntervalMs"]!.GetValue<int>().Should().BeEqualTo(200);
        await xdriveSettings["maxPollIntervalMs"]!.GetValue<int>().Should().BeEqualTo(2000);
        await xdriveSettings["eagerWindowMs"]!.GetValue<int>().Should().BeEqualTo(1000);
        await xdriveSettings["concurrency"]!.GetValue<int>().Should().BeEqualTo(4);
    }

    [Test]
    public async Task GenerateClientConfigContent_MasqueWithWarp_ShouldGenerateMasqueSettings()
    {
        var config = CoreConfigTestFactory.CreateConfig(ECoreType.Xray);
        CoreConfigTestFactory.BindAppManagerConfig(config);

        var node = new ProfileItem
        {
            IndexId = "node-masque-warp",
            ConfigType = EConfigType.MASQUE,
            CoreType = ECoreType.Xray,
            Remarks = "masque-warp",
            Address = "masque.example.com",
            Port = 443,
            Username = "user",
            Password = string.Empty,
        };
        node.SetProtocolExtra(new ProtocolExtraItem
        {
            MasquePath = "/tunnel",
            MasqueHeaders = "X-Test: value",
            WarpPublicKey = "public-key",
            WarpPrivateKey = "private-key",
            WarpAddress = "172.16.0.2/32, 2606:4700::2/128",
        });

        var context = CoreConfigTestFactory.CreateContext(config, node, ECoreType.Xray);
        var result = new CoreConfigV2rayService(context).GenerateClientConfigContent();

        await result.Success.Should().BeTrue();
        var generatedConfig = JsonNode.Parse(result.Data!.ToString()!)!;
        var proxy = generatedConfig["outbounds"]!.AsArray()
            .First(outbound => outbound!["tag"]!.GetValue<string>() == Global.ProxyTag)!;

        await proxy["protocol"]!.GetValue<string>().Should().BeEqualTo("masque");
        await proxy["settings"]!["address"]!.GetValue<string>().Should().BeEqualTo("masque.example.com");
        await proxy["settings"]!["port"]!.GetValue<int>().Should().BeEqualTo(443);
        await proxy["streamSettings"]!["network"]!.GetValue<string>().Should().BeEqualTo("masque");

        var masque = proxy["streamSettings"]!["masqueSettings"]!;
        await masque["path"]!.GetValue<string>().Should().BeEqualTo("/tunnel");
        // Custom headers replace the generated Basic Authorization header, matching desktop behavior.
        await masque["headers"]!["X-Test"]!.GetValue<string>().Should().BeEqualTo("value");
        await (masque["headers"]!["Authorization"] is null).Should().BeTrue();

        var warp = masque["warp"]!;
        await warp["publicKey"]!.GetValue<string>().Should().BeEqualTo("public-key");
        await warp["privateKey"]!.GetValue<string>().Should().BeEqualTo("private-key");
        var addresses = warp["address"]!.AsArray().Select(item => item!.GetValue<string>()).ToArray();
        await addresses.SequenceEqual(["172.16.0.2/32", "2606:4700::2/128"]).Should().BeTrue();
    }

    [Test]
    public async Task GenerateClientConfigContent_MasqueWithoutHeaders_ShouldGenerateBasicAuthorization()
    {
        var config = CoreConfigTestFactory.CreateConfig(ECoreType.Xray);
        CoreConfigTestFactory.BindAppManagerConfig(config);

        var node = new ProfileItem
        {
            IndexId = "node-masque-basic",
            ConfigType = EConfigType.MASQUE,
            CoreType = ECoreType.Xray,
            Remarks = "masque-basic",
            Address = "masque.example.com",
            Port = 443,
            Username = "user",
            Password = string.Empty,
        };
        node.SetProtocolExtra(new ProtocolExtraItem { MasquePath = "/tunnel" });

        var context = CoreConfigTestFactory.CreateContext(config, node, ECoreType.Xray);
        var result = new CoreConfigV2rayService(context).GenerateClientConfigContent();

        await result.Success.Should().BeTrue();
        var generatedConfig = JsonNode.Parse(result.Data!.ToString()!)!;
        var proxy = generatedConfig["outbounds"]!.AsArray()
            .First(outbound => outbound!["tag"]!.GetValue<string>() == Global.ProxyTag)!;
        var masque = proxy["streamSettings"]!["masqueSettings"]!;

        await masque["headers"]!["Authorization"]!.GetValue<string>()
            .Should().BeEqualTo($"Basic {Utils.Base64Encode("user:")}");
        await (masque["warp"] is null).Should().BeTrue();
    }

    [Test]
    public async Task GenerateClientConfigContent_CustomOutboundArray_ShouldReplaceWithOrderedOutbounds()
    {
        var config = CoreConfigTestFactory.CreateConfig(ECoreType.Xray);
        CoreConfigTestFactory.BindAppManagerConfig(config);

        var customNode = CoreConfigTestFactory.CreateCustomOutboundNode(ECoreType.Xray, "n-custom-array", "custom-array");
        var customJsonContent = """
        [
          {
            "protocol": "socks",
            "settings": { "servers": [{ "address": "1.2.3.4", "port": 1080 }] }
          },
          {
            "protocol": "freedom",
            "tag": "custom-direct-hop"
          }
        ]
        """;

        var context = CoreConfigTestFactory.CreateContext(config, customNode, ECoreType.Xray);
        context.CustomOutboundContent[customNode.IndexId] = customJsonContent;

        var result = new CoreConfigV2rayService(context).GenerateClientConfigContent();

        await result.Success.Should().BeTrue().Because($"ret msg: {result.Msg}");
        var generatedConfig = JsonNode.Parse(result.Data!.ToString()!)!;
        var outbounds = generatedConfig["outbounds"]!.AsArray();
        var proxyIndex = outbounds.Select((outbound, index) => new { outbound, index })
            .First(entry => entry.outbound!["tag"]!.GetValue<string>() == Global.ProxyTag).index;
        await outbounds[proxyIndex]!["protocol"]!.GetValue<string>().Should().BeEqualTo("socks");
        await outbounds[proxyIndex + 1]!["protocol"]!.GetValue<string>().Should().BeEqualTo("freedom");
        await outbounds[proxyIndex + 1]!["tag"]!.GetValue<string>().Should().BeEqualTo("custom-direct-hop");
    }

    [Test]
    public async Task GenerateClientConfigContent_FullConfigTemplateWithProxyDetourAndSockopt_ShouldApplyDetourWithoutThrowing()
    {
        var config = CoreConfigTestFactory.CreateConfig(ECoreType.Xray);
        config.CoreBasicItem.BindInterface = "eth0";
        CoreConfigTestFactory.BindAppManagerConfig(config);

        var node = CoreConfigTestFactory.CreateSocksNode(ECoreType.Xray, "n-pub", "public-socks");
        node.Address = "1.2.3.4";
        var context = CoreConfigTestFactory.CreateContext(config, node, ECoreType.Xray) with
        {
            FullConfigTemplate = new FullConfigTemplateItem
            {
                Enabled = true,
                CoreType = ECoreType.Xray,
                Config = """{"outbounds":[]}""",
                ProxyDetour = "detour-out",
            },
        };

        var result = new CoreConfigV2rayService(context).GenerateClientConfigContent();

        await result.Success.Should().BeTrue().Because($"ret msg: {result.Msg}");
        var generatedConfig = JsonNode.Parse(result.Data!.ToString()!)!;
        var proxy = generatedConfig["outbounds"]!.AsArray()
            .First(outbound => outbound!["tag"]!.GetValue<string>() == Global.ProxyTag)!;
        await proxy["streamSettings"]!["sockopt"]!["dialerProxy"]!.GetValue<string>().Should().BeEqualTo("detour-out");
    }

    [Test]
    public async Task GenerateClientConfigContent_FullConfigTemplateWithProxyDetour_ShouldSkipPrivateFlatAddress()
    {
        var config = CoreConfigTestFactory.CreateConfig(ECoreType.Xray);
        CoreConfigTestFactory.BindAppManagerConfig(config);

        var node = CoreConfigTestFactory.CreateSocksNode(ECoreType.Xray, "n-local", "local-socks");
        node.Address = "127.0.0.1";
        var context = CoreConfigTestFactory.CreateContext(config, node, ECoreType.Xray) with
        {
            FullConfigTemplate = new FullConfigTemplateItem
            {
                Enabled = true,
                CoreType = ECoreType.Xray,
                Config = """{"outbounds":[]}""",
                ProxyDetour = "detour-out",
            },
        };

        var result = new CoreConfigV2rayService(context).GenerateClientConfigContent();

        await result.Success.Should().BeTrue().Because($"ret msg: {result.Msg}");
        var generatedConfig = JsonNode.Parse(result.Data!.ToString()!)!;
        var proxy = generatedConfig["outbounds"]!.AsArray()
            .First(outbound => outbound!["tag"]!.GetValue<string>() == Global.ProxyTag)!;
        await (proxy["streamSettings"]?["sockopt"]?["dialerProxy"] is null).Should().BeTrue();
    }

    [Test]
    public async Task GenerateClientConfigContent_FullConfigTemplateWithProxyDetour_ShouldCheckWireGuardPeerEndpoint()
    {
        var config = CoreConfigTestFactory.CreateConfig(ECoreType.Xray);
        CoreConfigTestFactory.BindAppManagerConfig(config);

        var privateWg = new ProfileItem
        {
            IndexId = "n-wg-priv",
            ConfigType = EConfigType.WireGuard,
            CoreType = ECoreType.Xray,
            Remarks = "wg-private",
            Address = "192.168.1.5",
            Port = 51820,
            Password = "private-key",
        };
        privateWg.SetProtocolExtra(new ProtocolExtraItem
        {
            WgPublicKey = "public-key",
            WgInterfaceAddress = "10.0.0.2/32",
            WgMtu = 1420,
        });

        var privateContext = CoreConfigTestFactory.CreateContext(config, privateWg, ECoreType.Xray) with
        {
            FullConfigTemplate = new FullConfigTemplateItem
            {
                Enabled = true,
                CoreType = ECoreType.Xray,
                Config = """{"outbounds":[]}""",
                ProxyDetour = "detour-out",
            },
        };

        var privateResult = new CoreConfigV2rayService(privateContext).GenerateClientConfigContent();
        await privateResult.Success.Should().BeTrue().Because($"ret msg: {privateResult.Msg}");
        var privateCfg = JsonNode.Parse(privateResult.Data!.ToString()!)!;
        var privateProxy = privateCfg["outbounds"]!.AsArray()
            .First(outbound => outbound!["tag"]!.GetValue<string>() == Global.ProxyTag)!;
        await (privateProxy["streamSettings"]?["sockopt"]?["dialerProxy"] is null).Should().BeTrue();
    }
}
