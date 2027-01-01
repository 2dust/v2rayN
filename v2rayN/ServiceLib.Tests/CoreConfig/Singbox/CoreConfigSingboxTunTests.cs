namespace ServiceLib.Tests.CoreConfig.Singbox;

public class CoreConfigSingboxTunTests : CoreConfigSingboxServiceTestsBase
{
    [Test]
    [Arguments(true, true, true)]
    [Arguments(false, true, true)]
    [Arguments(true, false, true)]
    [Arguments(true, true, false)]
    public async Task Tun_OnlyRedirectsStrictAutomaticLinuxRoutes(bool linux, bool autoRoute, bool strict)
    {
        var config = CoreConfigTestFactory.CreateConfigWithTun(ECoreType.sing_box, false);
        config.TunModeItem.AutoRoute = autoRoute;
        CoreConfigTestFactory.BindAppManagerConfig(config);
        config.TunModeItem.StrictRoute = strict;
        var node = CoreConfigTestFactory.CreateSocksNode(ECoreType.sing_box);
        var context = CoreConfigTestFactory.CreateContext(config, node, ECoreType.sing_box) with { IsLinux = linux };

        var tun = GenerateConfig(context).inbounds.Single(i => i.type == "tun");
        await tun.AutoRedirect.Should().BeEqualTo(linux && autoRoute && strict ? true : (bool?)null);
    }

    [Test]
    [Arguments(true, true, 1280)]
    [Arguments(true, false, 1200)]
    [Arguments(false, true, 1200)]
    public async Task Tun_MtuFollowsRoutedAddressFamilies(bool autoRoute, bool hostV6, int mtu)
    {
        var config = CoreConfigTestFactory.CreateConfigWithTun(ECoreType.sing_box, false);
        config.TunModeItem.AutoRoute = autoRoute;
        CoreConfigTestFactory.BindAppManagerConfig(config);
        config.TunModeItem.Mtu = 1200;
        var node = CoreConfigTestFactory.CreateSocksNode(ECoreType.sing_box);
        var context = CoreConfigTestFactory.CreateContext(config, node, ECoreType.sing_box, hostV6);

        var tun = GenerateConfig(context with { IsMacOS = true }).inbounds.Single(i => i.type == "tun");
        await tun.interface_name.Should().BeNull();
        await tun.address.Any(a => a.Contains(':')).Should().BeEqualTo(hostV6 && autoRoute);
        await tun.mtu.Should().BeEqualTo(mtu);
        await config.TunModeItem.Mtu.Should().BeEqualTo(1200);
    }

    [Test]
    public async Task GenerateClientConfigContent_TunWithLoopbackPreSocks_ShouldKeepMixedInbound()
    {
        var config = CoreConfigTestFactory.CreateConfig(ECoreType.sing_box);
        CoreConfigTestFactory.BindAppManagerConfig(config);
        var node = CoreConfigTestFactory.CreateSocksNode(ECoreType.sing_box);
        node.Address = Global.Loopback;
        node.Port = 1080;
        var context = CoreConfigTestFactory.CreateContext(config, node, ECoreType.sing_box) with
        {
            IsTunEnabled = true,
        };

        var result = new CoreConfigSingboxService(context).GenerateClientConfigContent();

        await result.Success.Should().BeTrue().Because($"ret msg: {result.Msg}");
        var cfg = JsonUtils.Deserialize<SingboxConfig>(result.Data!.ToString())!;

        await cfg.inbounds.Should().Contain(i =>
            i.type == nameof(EInboundProtocol.mixed)
            && i.listen == Global.Loopback
            && i.listen_port == ConfigTextHandler.GetLocalPort());
        await cfg.inbounds.Should().Contain(i => i.type == "tun");
    }

    [Test]
    [Arguments(null)]
    [Arguments("Default")]
    public async Task GenerateClientConfigContent_TunDnsModeDefault_ShouldNotIncludeDnsMode(string? dnsMode)
    {
        var config = CoreConfigTestFactory.CreateConfig(ECoreType.sing_box);
        config.TunModeItem.EnableTun = true;
        config.TunModeItem.DnsMode = dnsMode;
        CoreConfigTestFactory.BindAppManagerConfig(config);
        var node = CoreConfigTestFactory.CreateSocksNode(ECoreType.sing_box);
        var context = CoreConfigTestFactory.CreateContext(config, node, ECoreType.sing_box) with
        {
            IsTunEnabled = true,
        };

        var result = new CoreConfigSingboxService(context).GenerateClientConfigContent();

        await result.Success.Should().BeTrue().Because($"ret msg: {result.Msg}");
        await result.Data!.ToString().Should().NotContain("\"dns_mode\"");
    }

    [Test]
    public async Task GenerateClientConfigContent_TunDnsModeDisabled_ShouldIncludeDnsMode()
    {
        var config = CoreConfigTestFactory.CreateConfig(ECoreType.sing_box);
        config.TunModeItem.EnableTun = true;
        config.TunModeItem.DnsMode = "disabled";
        CoreConfigTestFactory.BindAppManagerConfig(config);
        var node = CoreConfigTestFactory.CreateSocksNode(ECoreType.sing_box);
        var context = CoreConfigTestFactory.CreateContext(config, node, ECoreType.sing_box) with
        {
            IsTunEnabled = true,
        };

        var result = new CoreConfigSingboxService(context).GenerateClientConfigContent();

        await result.Success.Should().BeTrue().Because($"ret msg: {result.Msg}");
        var cfg = JsonUtils.Deserialize<SingboxConfig>(result.Data!.ToString())!;
        var tun = cfg.inbounds.First(i => i.type == "tun");
        await tun.dns_mode.Should().BeEqualTo("disabled");
    }

    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task GenerateClientConfigContent_TunDnsModeDisabled_ShouldNotIncludeGlobalDnsHijackRule(bool sniffingEnabled)
    {
        var config = CoreConfigTestFactory.CreateConfig(ECoreType.sing_box);
        config.TunModeItem.EnableTun = true;
        config.TunModeItem.DnsMode = "disabled";
        config.Inbound.First().SniffingEnabled = sniffingEnabled;
        CoreConfigTestFactory.BindAppManagerConfig(config);
        var node = CoreConfigTestFactory.CreateSocksNode(ECoreType.sing_box);
        var context = CoreConfigTestFactory.CreateContext(config, node, ECoreType.sing_box) with
        {
            IsTunEnabled = true,
        };

        var result = new CoreConfigSingboxService(context).GenerateClientConfigContent();

        await result.Success.Should().BeTrue().Because($"ret msg: {result.Msg}");
        var cfg = JsonUtils.Deserialize<SingboxConfig>(result.Data!.ToString())!;
        await cfg.route.rules.Any(
            r => r.action == "hijack-dns" && r.process_path == null).Should().BeFalse();
    }

    [Test]
    public async Task GenerateClientConfigContent_TunEnabled_ShouldKeepEmbeddedTunRules()
    {
        // The embedded tun rules reject local-network noise (NetBIOS/mDNS, multicast).
        // They are deserialized into List<Rule4Sbox>, so a schema mismatch in the
        // embedded template makes JsonUtils.Deserialize return null and silently
        // drops every one of them.
        var config = CoreConfigTestFactory.CreateConfig(ECoreType.sing_box);
        config.TunModeItem.EnableTun = true;
        CoreConfigTestFactory.BindAppManagerConfig(config);

        var node = CoreConfigTestFactory.CreateVmessNode(ECoreType.sing_box);
        var context = CoreConfigTestFactory.CreateContext(config, node, ECoreType.sing_box) with
        {
            IsTunEnabled = true,
        };

        var result = new CoreConfigSingboxService(context).GenerateClientConfigContent();

        await result.Success.Should().BeTrue().Because($"ret msg: {result.Msg}");
        var cfg = JsonUtils.Deserialize<SingboxConfig>(result.Data!.ToString())!;

        await cfg.route.rules.Should().Contain(
            r => r.action == "reject"
                && r.network != null && r.network.Contains("udp")
                && r.port != null && r.port.Contains(5353),
            "the embedded tun rules must reject mDNS/NetBIOS noise");
        await cfg.route.rules.Should().Contain(
            r => r.action == "reject"
                && r.ip_cidr != null && r.ip_cidr.Contains("224.0.0.0/3"),
            "the embedded tun rules must reject multicast traffic");
    }

    [Test]
    public async Task GenerateClientConfigContent_TunEnabled_ShouldRejectTrafficToTunOwnAddresses()
    {
        // Regression test: traffic addressed to the TUN interface's own addresses must
        // never reach an outbound. auto_route hijacks the default route, so `direct`
        // writes such a packet straight back into the TUN, which routes it to the
        // outbound again - an infinite loop that pins a CPU core. Observed in the wild
        // with WebRTC ICE connectivity checks against the TUN's own fc00::/7 ULA
        // address, sustaining ~8k packets/s out of the TUN interface.
        var config = CoreConfigTestFactory.CreateConfig(ECoreType.sing_box);
        config.TunModeItem.EnableTun = true;
        config.TunModeItem.EnableIPv6Address = true;
        CoreConfigTestFactory.BindAppManagerConfig(config);

        var node = CoreConfigTestFactory.CreateVmessNode(ECoreType.sing_box);
        var context = CoreConfigTestFactory.CreateContext(config, node, ECoreType.sing_box) with
        {
            IsTunEnabled = true,
        };

        var result = new CoreConfigSingboxService(context).GenerateClientConfigContent();

        await result.Success.Should().BeTrue().Because($"ret msg: {result.Msg}");
        var cfg = JsonUtils.Deserialize<SingboxConfig>(result.Data!.ToString())!;
        var tun = cfg.inbounds.First(i => i.type == "tun");
        //tun.address.Should().NotBeNullOrEmpty();
        await tun.address.Should().NotBeNull();
        await tun.address.Should().NotBeEmpty();

        foreach (var address in tun.address!)
        {
            var self = IPAddress.Parse(address.Split('/').First());
            var hostBits = self.AddressFamily == AddressFamily.InterNetworkV6 ? 128 : 32;
            var expected = $"{self}/{hostBits}";
            await cfg.route.rules.Should().Contain(
                r => r.action == "reject" && r.ip_cidr != null && r.ip_cidr.Contains(expected),
                $"traffic to the TUN's own address '{address}' must be rejected, not routed");
        }

        // The match has to stay on the addresses themselves. sing-tun derives the TUN's DNS
        // entry from the address right after the interface's own, and every prefix offered
        // here leaves room for it, so a prefix match would drop system name lookups too.
        var dropRule = cfg.route.rules.First(r =>
            r.action == "reject" && r.method == "drop" && r.ip_cidr?.Count > 0);
        //dropRule.ip_cidr!.Should().OnlyContain(c =>
        //    c.EndsWith("/32", StringComparison.Ordinal) || c.EndsWith("/128", StringComparison.Ordinal));
        await dropRule.ip_cidr.Should().All(c => c.EndsWith("/32", StringComparison.Ordinal) || c.EndsWith("/128", StringComparison.Ordinal));
    }

    [Test]
    public async Task GenerateClientConfigContent_TunSystemStackWithIpv6_ShouldUsePrefixWithPeerAddress()
    {
        // Regression test for #9820: sing-box fails with "need one more IPv6 address in
        // first prefix for system stack" when the TUN inbound uses a /128 IPv6 prefix.
        var config = CoreConfigTestFactory.CreateConfig(ECoreType.sing_box);
        config.TunModeItem.EnableTun = true;
        // config.TunModeItem.Stack = "system";
        config.TunModeItem.EnableIPv6Address = true;
        CoreConfigTestFactory.BindAppManagerConfig(config);

        var node = CoreConfigTestFactory.CreateVmessNode(ECoreType.sing_box);
        var context = CoreConfigTestFactory.CreateContext(config, node, ECoreType.sing_box) with
        {
            IsTunEnabled = true,
        };

        var result = new CoreConfigSingboxService(context).GenerateClientConfigContent();

        await result.Success.Should().BeTrue().Because($"ret msg: {result.Msg}");
        var cfg = JsonUtils.Deserialize<SingboxConfig>(result.Data!.ToString())!;
        var tun = cfg.inbounds.First(i => i.type == "tun");

        await tun.address.Should().NotBeNull();
        await tun.address.Should().NotBeEmpty();
        foreach (var address in tun.address!)
        {
            var prefixLength = int.Parse(address[(address.LastIndexOf('/') + 1)..]);
            var isIpv6 = address.Contains(':');
            await prefixLength.Should().BeLessThanOrEqualTo(isIpv6 ? 126 : 30,
                $"'{address}' must leave room for the peer address the system stack derives");
        }
    }
}
