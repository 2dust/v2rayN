namespace ServiceLib.Tests.CoreConfig;

[NotInParallel]
public class NativeNaiveTests
{
    [Test]
    [Arguments(null, ECoreType.sing_box)]
    [Arguments(ECoreType.Xray, ECoreType.sing_box)]
    [Arguments(ECoreType.sing_box, ECoreType.sing_box)]
    [Arguments(ECoreType.naiveproxy, ECoreType.naiveproxy)]
    public async Task Save_PreservesSupportedCore(ECoreType? selected, ECoreType expected)
    {
        var node = NaiveFmt.Resolve("naive+https://user:pass@example.org", out _)!;
        node.CoreType = selected;
        var result = await ConfigDbHandler.AddNaiveServer(node, false);

        await result.Should().BeEqualTo(0);
        await node.CoreType.Should().BeEqualTo(expected);
    }

    [Test]
    public async Task Generate_QuicWithSni_MapsToIpv6AndEscapesCredentials()
    {
        var node = NaiveFmt.Resolve("naive+quic://u%3As:p%40ss%2B%23@[2001:db8::1]:8443?insecure-concurrency=3", out _)!;
        node.Sni = "proxy.example";
        var context = CoreConfigTestFactory.CreateContext(CoreConfigTestFactory.CreateConfig(), node, ECoreType.naiveproxy)
            with { NativeNaivePort = 12345 };

        var result = await CoreConfigHandler.GenerateClientConfig(context, null);

        await result.Success.Should().BeTrue();
        var json = JsonNode.Parse((string)result.Data)!;
        await json["listen"]!.GetValue<string>().Should().BeEqualTo("socks://127.0.0.1:12345");
        await json["proxy"]!.GetValue<string>().Should().BeEqualTo("quic://u%3As:p%40ss%2B%23@proxy.example:8443");
        await json["host-resolver-rules"]!.GetValue<string>().Should().BeEqualTo("MAP proxy.example [2001:db8::1]");
        await json["insecure-concurrency"]!.GetValue<int>().Should().BeEqualTo(3);
    }

    [Test]
    public async Task Speedtest_UsesAssignedPortAndPasswordOnlyHttps()
    {
        var config = CoreConfigTestFactory.CreateConfig();
        CoreConfigTestFactory.BindAppManagerConfig(config);
        var node = NaiveFmt.Resolve("naive+https://secret@example.org", out _)!;
        var context = CoreConfigTestFactory.CreateContext(config, node, ECoreType.naiveproxy);
        var item = new ServerTestItem();
        var path = Path.GetTempFileName();
        try
        {
            var result = await CoreConfigHandler.GenerateClientSpeedtestConfig(config, context, item, path);

            await result.Success.Should().BeTrue();
            await item.AllowTest.Should().BeTrue();
            var json = JsonNode.Parse(await File.ReadAllTextAsync(path))!.AsObject();
            await json["listen"]!.GetValue<string>().Should().BeEqualTo($"socks://127.0.0.1:{item.Port}");
            await json["proxy"]!.GetValue<string>().Should().BeEqualTo("https://:secret@example.org:443");
            await json.ContainsKey("insecure-concurrency").Should().BeFalse();
            await json.ContainsKey("host-resolver-rules").Should().BeFalse();
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Test]
    public async Task Generate_RejectsUnsupportedCertificatePin()
    {
        var node = NaiveFmt.Resolve("naive+https://user:pass@example.org", out _)!;
        node.CertSha = "test-pin";
        var context = CoreConfigTestFactory.CreateContext(CoreConfigTestFactory.CreateConfig(), node, ECoreType.naiveproxy)
            with { NativeNaivePort = 12345 };

        var result = await CoreConfigHandler.GenerateClientConfig(context, null);

        await result.Success.Should().BeFalse();
    }

    [Test]
    [Arguments(false, true, ECoreType.Xray, ECoreType.Xray)]
    [Arguments(false, false, ECoreType.sing_box, ECoreType.sing_box)]
    [Arguments(true, true, ECoreType.Xray, ECoreType.sing_box)]
    [Arguments(true, false, ECoreType.Xray, ECoreType.Xray)]
    [Arguments(true, false, ECoreType.sing_box, ECoreType.sing_box)]
    public async Task BuildAll_FrontendUsesNativeListener(bool tun, bool legacy, ECoreType selected, ECoreType frontend)
    {
        TestDatabase.Initialize();
        SQLiteHelper.Instance.CreateTable<FullConfigTemplateItem>();
        SQLiteHelper.Instance.CreateTable<DNSItem>();
        SQLiteHelper.Instance.CreateTable<RoutingItem>();
        var config = CoreConfigTestFactory.CreateConfig();
        config.TunModeItem.EnableTun = tun;
        config.TunModeItem.EnableLegacyProtect = legacy;
        config.CoreTypeItem.Add(new CoreTypeItem { ConfigType = EConfigType.Custom, CoreType = selected });
        CoreConfigTestFactory.BindAppManagerConfig(config);
        var node = NaiveFmt.Resolve("naive+https://user:pass@proxy.example", out _)!;
        node.CoreType = ECoreType.naiveproxy;
        await ConfigDbHandler.AddNaiveServer(node, false);

        var built = await CoreConfigContextBuilder.BuildAll(config, node);

        await built.Success.Should().BeTrue();
        var main = built.MainResult.Context;
        var pre = built.PreSocksResult!.Context;
        await main.IsTunEnabled.Should().BeFalse();
        await pre.IsTunEnabled.Should().BeEqualTo(tun);
        await pre.RunCoreType.Should().BeEqualTo(frontend);
        await pre.Node.ConfigType.Should().BeEqualTo(EConfigType.SOCKS);
        await pre.Node.Address.Should().BeEqualTo(Global.Loopback);
        await pre.ProtectCoreTypeList.Contains(ECoreType.naiveproxy).Should().BeTrue();
        await pre.ProtectDomainList.Contains(node.Address).Should().BeTrue();
        await (pre.Node.Port != config.Inbound[0].LocalPort).Should().BeTrue();
        var generated = await CoreConfigHandler.GenerateClientConfig(main, null);
        var json = JsonNode.Parse((string)generated.Data)!;
        await json["listen"]!.GetValue<string>().Should().BeEqualTo($"socks://127.0.0.1:{pre.Node.Port}");
        // Both generators only add a process rule when the executable exists.
        var path = Utils.GetBinPath(Utils.GetExeName("naive"), nameof(ECoreType.naiveproxy));
        using var placeholder = tun && !File.Exists(path)
            ? new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.Read, 1, FileOptions.DeleteOnClose)
            : null;
        var local = await CoreConfigHandler.GenerateClientConfig(pre with { RoutingItem = new RoutingItem { RuleSet = "[]" } }, null);
        await local.Success.Should().BeTrue();
        var frontendJson = JsonNode.Parse((string)local.Data)!;
        var xray = frontend == ECoreType.Xray;
        var proxy = frontendJson["outbounds"]!.AsArray().First(o => o!["tag"]?.GetValue<string>() == Global.ProxyTag)!;
        var target = xray ? proxy["settings"]! : proxy;
        await target[xray ? "address" : "server"]!.GetValue<string>().Should().BeEqualTo(Global.Loopback);
        await target[xray ? "port" : "server_port"]!.GetValue<int>().Should().BeEqualTo(pre.Node.Port);

        var rules = frontendJson[xray ? "routing" : "route"]!["rules"]!.AsArray();
        var directNaive = rules.Any(rule =>
            rule![xray ? "outboundTag" : "outbound"]?.GetValue<string>() == Global.DirectTag
            && rule[xray ? "process" : "process_path"]?.AsArray().Any(p => p!.GetValue<string>() == path) == true);
        await directNaive.Should().BeEqualTo(tun);
    }
}
