namespace ServiceLib.Tests.CoreConfig;

public class WhisperTests
{
    private const string Mask = """{"tcp":[{"type":"whisper","settings":{"domain":"static.example.com"}}]}""";

    private static ProfileItem CreateNode(ECoreType coreType, string? domain = null, string? finalmask = null)
    {
        var node = new ProfileItem
        {
            IndexId = "n-whisper",
            ConfigType = EConfigType.VLESS,
            CoreType = coreType,
            Remarks = "whisper",
            Address = "node.example.com",
            Port = 53,
            Password = "01234567-89ab-cdef-0123-456789abcdef",
            Network = nameof(ETransport.raw),
            StreamSecurity = Global.StreamSecurityReality,
            PublicKey = "test-public-key",
            Sni = "www.example.com",
            Fingerprint = "chrome",
            Finalmask = finalmask ?? string.Empty,
        };
        node.SetProtocolExtra(new ProtocolExtraItem { VlessEncryption = Global.None, Flow = "xtls-rprx-vision" });
        node.SetTransportExtra(new TransportExtraItem
        {
            RawHeaderType = finalmask == null ? Global.RawHeaderWhisper : Global.None,
            Host = domain,
        });
        return node;
    }

    private static async Task<JsonNode> Generate(Config config, ProfileItem node)
    {
        CoreConfigTestFactory.BindAppManagerConfig(config);
        var context = CoreConfigTestFactory.CreateContext(config, node, ECoreType.Xray);
        var result = new CoreConfigV2rayService(context).GenerateClientConfigContent();
        await result.Success.Should().BeTrue();
        return JsonNode.Parse(result.Data!.ToString()!)!;
    }

    private static JsonNode StreamSettings(JsonNode config)
    {
        return config["outbounds"]!.AsArray()
            .First(outbound => outbound!["tag"]!.GetValue<string>() == Global.ProxyTag)!["streamSettings"]!;
    }

    [Test]
    [Arguments(null)]
    [Arguments("static.example.com")]
    public async Task HeaderType_ShouldBecomeTheFirstTcpMask(string? domain)
    {
        var config = CoreConfigTestFactory.CreateConfig(ECoreType.Xray);
        // A fragment mask would have no TCP connection to work on.
        config.CoreBasicItem.EnableFragment = true;

        var stream = StreamSettings(await Generate(config, CreateNode(ECoreType.Xray, domain)));

        await stream["network"]!.GetValue<string>().Should().BeEqualTo("raw");
        await stream["security"]!.GetValue<string>().Should().BeEqualTo("reality");
        var masks = stream["finalmask"]!["tcp"]!.AsArray();
        await masks.Count.Should().BeEqualTo(1);
        await masks[0]!["type"]!.GetValue<string>().Should().BeEqualTo("whisper");
        await (masks[0]!["settings"]?["domain"]?.GetValue<string>()).Should().BeEqualTo(domain);
    }

    [Test]
    public async Task Finalmask_ShouldReachTheCoreAsItIs()
    {
        var config = CoreConfigTestFactory.CreateConfig(ECoreType.Xray);

        var stream = StreamSettings(await Generate(config, CreateNode(ECoreType.Xray, finalmask: Mask)));

        var masks = stream["finalmask"]!["tcp"]!.AsArray();
        await masks.Count.Should().BeEqualTo(1);
        await masks[0]!["settings"]!["domain"]!.GetValue<string>().Should().BeEqualTo("static.example.com");
    }

    /// <summary>
    ///     Plain VLESS, as the link in docs/whisper.md of the V2bX fork has it. The key stands in for
    ///     TLS; without it such a node is refused, here and by Xray.
    /// </summary>
    [Test]
    public async Task PlainVless_ShouldNeedTheKey()
    {
        const string key = "A6EHv_POEL4dcN0Y50vAmWfk1jCbpQ1fHdyGZBJVMbg";
        const string link = "vless://01234567-89ab-cdef-0123-456789abcdef@8.8.8.8:53?type=tcp&security=none&encryption=none"
                            + "&headerType=whisper&host=cdn.akamai.net";

        var node = VLESSFmt.Resolve($"{link}&path={key}#whisper", out _)!;
        await InsecureNodeChecker.IsInsecure(node, ECoreType.Xray).Should().BeFalse();
        await NodeValidator.Validate(node, ECoreType.Xray).Success.Should().BeTrue();

        node.IndexId = "n-whisper";
        node.CoreType = ECoreType.Xray;
        var stream = StreamSettings(await Generate(CoreConfigTestFactory.CreateConfig(ECoreType.Xray), node));
        var settings = stream["finalmask"]!["tcp"]![0]!["settings"]!;
        await settings["domain"]!.GetValue<string>().Should().BeEqualTo("cdn.akamai.net");
        await settings["key"]!.GetValue<string>().Should().BeEqualTo(key);

        await InsecureNodeChecker.IsInsecure(VLESSFmt.Resolve(link + "#whisper", out _)!, ECoreType.Xray).Should().BeTrue();
    }

    /// <summary>The link that "V2bX whisper" prints the end of.</summary>
    [Test]
    public async Task EchoLink_ShouldBecomeTheEchoMask()
    {
        const string key = "A6EHv_POEL4dcN0Y50vAmWfk1jCbpQ1fHdyGZBJVMbg";
        const string link = "vless://01234567-89ab-cdef-0123-456789abcdef@8.8.8.8:53?type=tcp&security=none&encryption=none"
                            + "&headerType=echo";

        var node = VLESSFmt.Resolve($"{link}&path={key}#echo", out _)!;
        await WhisperMask.TypeOf(node).Should().BeEqualTo("echo");
        await WhisperMask.TypeOf(VLESSFmt.Resolve(VLESSFmt.ToUri(node)!, out _)).Should().BeEqualTo("echo");
        await InsecureNodeChecker.IsInsecure(node, ECoreType.Xray).Should().BeFalse();
        await InsecureNodeChecker.IsInsecure(VLESSFmt.Resolve(link + "#echo", out _)!, ECoreType.Xray).Should().BeTrue();
        await NodeValidator.Validate(node, ECoreType.Xray).Success.Should().BeTrue();
        await NodeValidator.Validate(node, ECoreType.sing_box).Success.Should().BeFalse();

        node.IndexId = "n-echo";
        node.CoreType = ECoreType.Xray;
        var masks = StreamSettings(await Generate(CoreConfigTestFactory.CreateConfig(ECoreType.Xray), node))["finalmask"]!["tcp"]!.AsArray();
        await masks.Count.Should().BeEqualTo(1);
        await masks[0]!["type"]!.GetValue<string>().Should().BeEqualTo("echo");
        await masks[0]!["settings"]!["key"]!.GetValue<string>().Should().BeEqualTo(key);
        await (masks[0]!["settings"]!["domain"] == null).Should().BeTrue();
    }

    [Test]
    public async Task IsUsedBy_ShouldRecognizeBothForms()
    {
        await WhisperMask.IsUsedBy(CreateNode(ECoreType.Xray)).Should().BeTrue();
        await WhisperMask.IsUsedBy(CreateNode(ECoreType.Xray, finalmask: Mask)).Should().BeTrue();
        await WhisperMask.IsUsedBy(CreateNode(ECoreType.Xray, finalmask: """{"tcp":[{"type":"fragment"}]}""")).Should().BeFalse();
        await WhisperMask.IsUsedBy(CreateNode(ECoreType.Xray, finalmask: "whisper, but not JSON")).Should().BeFalse();
        await WhisperMask.IsUsedBy(CoreConfigTestFactory.CreateVmessNode(ECoreType.Xray)).Should().BeFalse();
    }

    [Test]
    public async Task ShareLink_ShouldKeepWhisper()
    {
        foreach (var node in new[] { CreateNode(ECoreType.Xray, "static.example.com"), CreateNode(ECoreType.Xray, finalmask: Mask) })
        {
            var uri = VLESSFmt.ToUri(node);
            var resolved = VLESSFmt.Resolve(uri!, out _);

            await resolved.Should().NotBeNull();
            await WhisperMask.IsUsedBy(resolved).Should().BeTrue();
        }
    }

    /// <summary>
    ///     TUN mode answers the core's own DNS queries itself. Whisper's packets go to port 53 of the
    ///     node and must not be taken for them.
    /// </summary>
    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task Tun_ShouldLetWhisperOutOnPort53(bool whisper)
    {
        var config = CoreConfigTestFactory.CreateConfigWithTun(ECoreType.Xray, enableIPv6Address: false);
        CoreConfigTestFactory.BindAppManagerConfig(config);
        var node = whisper ? CreateNode(ECoreType.Xray) : CoreConfigTestFactory.CreateVmessNode(ECoreType.Xray);
        var context = CoreConfigTestFactory.CreateContext(config, node, ECoreType.Xray) with
        {
            ProtectCoreTypeList = [ECoreType.Xray],
        };

        var result = new CoreConfigV2rayService(context).GenerateClientConfigContent();

        await result.Success.Should().BeTrue();
        var rules = JsonUtils.Deserialize<V2rayConfig>(result.Data!.ToString())!.routing.rules;
        var hijack = rules.FindIndex(r => r.port == "53" && r.process?.Contains("xray/") == true);
        var direct = rules.FindIndex(r => r.port == null && r.process?.Contains("xray/") == true);
        var catchAll = rules.FindIndex(r => r.port == "53" && r.inboundTag?.Contains("tun") == true);

        await (hijack >= 0 && hijack < direct && direct < catchAll).Should().BeTrue();
        await rules[direct].outboundTag.Should().BeEqualTo(Global.DirectTag);
        await (rules[hijack].ip is { Count: > 0 }).Should().BeEqualTo(whisper);
    }

    [Test]
    public async Task Singbox_ShouldBeRefused()
    {
        var result = NodeValidator.Validate(CreateNode(ECoreType.sing_box), ECoreType.sing_box);

        await result.Success.Should().BeFalse();
        await NodeValidator.Validate(CreateNode(ECoreType.Xray), ECoreType.Xray).Success.Should().BeTrue();
    }

    /// <summary>The Xray of XTLS has no Whisper: updating to it would cut off every such node.</summary>
    [Test]
    public async Task XrayUpdates_ShouldNotBeOffered()
    {
        await CoreInfoManager.Instance.GetCheckUpdateCoreTypes().Contains(ECoreType.Xray).Should().BeFalse();
    }
}
