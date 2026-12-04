namespace ServiceLib.Tests.CoreConfig.V2ray;

public class CoreConfigV2rayTunTests : CoreConfigV2rayServiceTestsBase
{
    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task GenerateClientConfigContent_Tun_ShouldRouteIPv6IntoTunnel(bool enableIPv6Address)
    {
        var config = CoreConfigTestFactory.CreateConfigWithTun(ECoreType.Xray, enableIPv6Address);
        CoreConfigTestFactory.BindAppManagerConfig(config);

        var node = CoreConfigTestFactory.CreateVmessNode(ECoreType.Xray, "n-main", "main");
        var context = CoreConfigTestFactory.CreateContext(config, node, ECoreType.Xray);

        var result = new CoreConfigV2rayService(context).GenerateClientConfigContent();

        await result.Success.Should().BeTrue();
        var cfg = JsonUtils.Deserialize<V2rayConfig>(result.Data!.ToString())!;
        var tunInbound = cfg.inbounds.FirstOrDefault(i => i.protocol == "tun");

        await tunInbound.Should().NotBeNull();
        await tunInbound!.settings.autoSystemRoutingTable.Should().Contain("0.0.0.0/0");
        await tunInbound.settings.autoSystemRoutingTable.Should().Contain("::/0");

        // EnableIPv6Address governs the interface address only, never the routing table.
        await tunInbound.settings.gateway.Should().HaveCount(enableIPv6Address ? 2 : 1);
    }

    [Test]
    public async Task GenerateClientConfigContent_Tun_ShouldSkipIPv6RouteWithoutGlobalIPv6()
    {
        // A host without a global IPv6 address has no IPv6 traffic that could bypass the tunnel,
        // while ::/0 would pull IPv6 attempts into a tunnel they cannot leave.
        var config = CoreConfigTestFactory.CreateConfigWithTun(ECoreType.Xray, enableIPv6Address: false);
        CoreConfigTestFactory.BindAppManagerConfig(config);

        var node = CoreConfigTestFactory.CreateVmessNode(ECoreType.Xray, "n-main", "main");
        var context = CoreConfigTestFactory.CreateContext(config, node, ECoreType.Xray, hasGlobalIPv6Address: false);

        var result = new CoreConfigV2rayService(context).GenerateClientConfigContent();

        await result.Success.Should().BeTrue();
        var cfg = JsonUtils.Deserialize<V2rayConfig>(result.Data!.ToString())!;
        var tunInbound = cfg.inbounds.FirstOrDefault(i => i.protocol == "tun");

        await tunInbound.Should().NotBeNull();
        await tunInbound!.settings.autoSystemRoutingTable.Should().Contain("0.0.0.0/0");
        var ipv6Routes = tunInbound.settings.autoSystemRoutingTable!.Where(x => x.Contains(':')).ToList();
        await ipv6Routes.Should().BeEmpty();
    }

    [Test]
    public async Task GenerateClientConfigContent_Tun_ShouldRouteIPv6WhenEnabledWithoutGlobalIPv6()
    {
        // Hosts behind NAT66 hold only ULA addresses, so EnableIPv6Address must still route ::/0.
        var config = CoreConfigTestFactory.CreateConfigWithTun(ECoreType.Xray, enableIPv6Address: true);
        CoreConfigTestFactory.BindAppManagerConfig(config);

        var node = CoreConfigTestFactory.CreateVmessNode(ECoreType.Xray, "n-main", "main");
        var context = CoreConfigTestFactory.CreateContext(config, node, ECoreType.Xray, hasGlobalIPv6Address: false);

        var result = new CoreConfigV2rayService(context).GenerateClientConfigContent();

        await result.Success.Should().BeTrue();
        var cfg = JsonUtils.Deserialize<V2rayConfig>(result.Data!.ToString())!;
        var tunInbound = cfg.inbounds.FirstOrDefault(i => i.protocol == "tun");

        await tunInbound.Should().NotBeNull();
        await tunInbound!.settings.autoSystemRoutingTable.Should().Contain("::/0");
    }

    [Test]
    public async Task GenerateClientConfigContent_TunRouteExcludeAddress_ShouldSkipIPv6RangesWithoutGlobalIPv6()
    {
        var config = CoreConfigTestFactory.CreateConfigWithTunRouteExcludeAddress(ECoreType.Xray);
        config.TunModeItem.EnableIPv6Address = false;
        CoreConfigTestFactory.BindAppManagerConfig(config);

        var node = CoreConfigTestFactory.CreateVmessNode(ECoreType.Xray, "n-main", "main");
        var context = CoreConfigTestFactory.CreateContext(config, node, ECoreType.Xray, hasGlobalIPv6Address: false);

        var result = new CoreConfigV2rayService(context).GenerateClientConfigContent();

        await result.Success.Should().BeTrue();
        var cfg = JsonUtils.Deserialize<V2rayConfig>(result.Data!.ToString())!;
        var tunInbound = cfg.inbounds.FirstOrDefault(i => i.protocol == "tun");

        await tunInbound.Should().NotBeNull();
        await tunInbound!.settings.autoSystemRoutingTable.Should().NotBeEmpty();
        var ipv6Routes = tunInbound.settings.autoSystemRoutingTable!.Where(x => x.Contains(':')).ToList();
        await ipv6Routes.Should().BeEmpty();
    }

    [Test]
    public async Task GenerateClientConfigContent_TunRouteExcludeAddress_ShouldIncludeIPv6Ranges()
    {
        var config = CoreConfigTestFactory.CreateConfigWithTunRouteExcludeAddress(ECoreType.Xray);
        config.TunModeItem.EnableIPv6Address = false;
        CoreConfigTestFactory.BindAppManagerConfig(config);

        var node = CoreConfigTestFactory.CreateVmessNode(ECoreType.Xray, "n-main", "main");
        var context = CoreConfigTestFactory.CreateContext(config, node, ECoreType.Xray);

        var result = new CoreConfigV2rayService(context).GenerateClientConfigContent();

        await result.Success.Should().BeTrue();
        var cfg = JsonUtils.Deserialize<V2rayConfig>(result.Data!.ToString())!;
        var tunInbound = cfg.inbounds.FirstOrDefault(i => i.protocol == "tun");

        await tunInbound.Should().NotBeNull();
        await tunInbound!.settings.autoSystemRoutingTable.Should().Contain(x => x.Contains(':'));
    }

    [Test]
    public async Task GenerateClientConfigContent_TunRouteExcludeAddress()
    {
        var config = CoreConfigTestFactory.CreateConfigWithTunRouteExcludeAddress(ECoreType.Xray);
        CoreConfigTestFactory.BindAppManagerConfig(config);

        var node = CoreConfigTestFactory.CreateVmessNode(ECoreType.Xray, "n-main", "main");
        var context = CoreConfigTestFactory.CreateContext(config, node, ECoreType.Xray);

        var result = new CoreConfigV2rayService(context).GenerateClientConfigContent();

        await result.Success.Should().BeTrue();

        var cfg = JsonUtils.Deserialize<V2rayConfig>(result.Data!.ToString())!;
        var tunInbound = cfg.inbounds.FirstOrDefault(i => i.protocol == "tun");

        await tunInbound.Should().NotBeNull();

        await tunInbound!.settings.autoSystemRoutingTable.Should().NotContain("0.0.0.0/0");
        await tunInbound!.settings.autoSystemRoutingTable.Should().Contain("10.0.0.0/32");
        await tunInbound!.settings.autoSystemRoutingTable.Should().Contain("10.0.0.2/31");
    }

    [Test]
    [Arguments("0.0.0.0/0", "::/0")]
    [Arguments("::/0", "0.0.0.0/0")]
    [Arguments("0.0.0.0/1", "128.0.0.0/1,::/0")]
    [Arguments("::/1", "0.0.0.0/0,8000::/1")]
    public async Task GenerateClientConfigContent_TunExclusion_ShouldPreserveRemainingRoutes(
        string excludedNetwork, string expectedRoutes)
    {
        var config = CoreConfigTestFactory.CreateConfigWithTun(ECoreType.Xray, true);
        config.TunModeItem.RouteExcludeAddress = [excludedNetwork];
        var generated = await GenerateConfig(config);

        var routes = generated.inbounds.Single(i => i.protocol == "tun").settings.autoSystemRoutingTable;
        await routes.Should().BeEquivalentTo(expectedRoutes.Split(','), StringComparer.Ordinal);
    }

    [Test]
    public async Task GenerateClientConfigContent_TunExclusions_ShouldHandleOverlappingAndDuplicateNetworks()
    {
        var config = CoreConfigTestFactory.CreateConfigWithTun(ECoreType.Xray, true);
        config.TunModeItem.RouteExcludeAddress =
        [
            "0.0.0.0/1", "128.0.0.1/2", "128.0.0.1/2", "128.0.0.1/32",
            "::/1", "8000::1/2", "8000::1/128"
        ];
        var generated = await GenerateConfig(config);

        var routes = generated.inbounds.Single(i => i.protocol == "tun").settings.autoSystemRoutingTable;
        await routes.Should().BeEquivalentTo(new[] { "192.0.0.0/2", "c000::/2" }, StringComparer.Ordinal);
    }

    [Test]
    public async Task GenerateClientConfigContent_TunExclusions_ShouldAllowExcludingBothAddressFamilies()
    {
        var config = CoreConfigTestFactory.CreateConfigWithTun(ECoreType.Xray, true);
        config.TunModeItem.RouteExcludeAddress = ["0.0.0.0/0", "::/0"];
        var generated = await GenerateConfig(config);

        var routes = generated.inbounds.Single(i => i.protocol == "tun").settings.autoSystemRoutingTable;
        await routes.Should().BeEmpty();
    }

    [Test]
    public async Task GenerateClientConfigContent_TunHostExclusions_ShouldPreserveNeighbouringAddresses()
    {
        var config = CoreConfigTestFactory.CreateConfigWithTun(ECoreType.Xray, true);
        config.TunModeItem.RouteExcludeAddress =
        [
            "0.0.0.0/32", "255.255.255.255/32",
            "::/128", "ffff:ffff:ffff:ffff:ffff:ffff:ffff:ffff/128"
        ];
        var generated = await GenerateConfig(config);
        var routes = generated.inbounds.Single(i => i.protocol == "tun").settings.autoSystemRoutingTable
            .Select(IPNetwork.Parse).ToArray();

        foreach (var address in new[]
                 {
                     "0.0.0.0", "255.255.255.255", "::", "ffff:ffff:ffff:ffff:ffff:ffff:ffff:ffff"
                 })
        {
            await routes.Any(route => route.Contains(IPAddress.Parse(address))).Should().BeFalse();
        }
        foreach (var address in new[]
                 {
                     "0.0.0.1", "255.255.255.254", "::1", "ffff:ffff:ffff:ffff:ffff:ffff:ffff:fffe"
                 })
        {
            await routes.Any(route => route.Contains(IPAddress.Parse(address))).Should().BeTrue();
        }
    }

    [Test]
    [Arguments("192.168.0.0/16")]
    [Arguments("127.0.0.0/8,192.168.0.0/16")]
    public async Task GenerateClientConfigContent_TunExclusions_OnMacOS_ShouldAvoidZeroDestinationIpv4Routes(
        string exclusionsCsv)
    {
        var exclusions = exclusionsCsv.Split(',');
        var config = CoreConfigTestFactory.CreateConfigWithTun(ECoreType.Xray, enableIPv6Address: false);
        config.TunModeItem.RouteExcludeAddress = [.. exclusions];
        CoreConfigTestFactory.BindAppManagerConfig(config);

        var node = CoreConfigTestFactory.CreateVmessNode(ECoreType.Xray, "n-main", "main");
        var context = CoreConfigTestFactory.CreateContext(config, node, ECoreType.Xray, hasGlobalIPv6Address: false) with
        {
            IsMacOS = true,
        };

        var generated = GenerateConfig(context);
        var routeStrings = generated.inbounds.Single(i => i.protocol == "tun").settings.autoSystemRoutingTable!;
        var routes = routeStrings.Select(IPNetwork.Parse).ToArray();

        await routes.Should().NotBeEmpty();
        await routes.Any(r => r.BaseAddress.Equals(IPAddress.Any)).Should().BeFalse();
        await routeStrings.Any(r => r.Contains(':')).Should().BeFalse();

        foreach (var excluded in exclusions.Select(IPNetwork.Parse))
        {
            await routes.Any(r => r.Contains(excluded.BaseAddress)).Should().BeFalse();
        }

        await routes.Any(r => r.Contains(IPAddress.Parse("192.168.31.1"))).Should().BeFalse();
        await routes.Any(r => r.Contains(IPAddress.Parse("0.0.0.1"))).Should().BeFalse();
        await routes.Any(r => r.Contains(IPAddress.Parse("1.1.1.1"))).Should().BeTrue();
        await routes.Any(r => r.Contains(IPAddress.Parse("192.167.255.255"))).Should().BeTrue();
        await routes.Any(r => r.Contains(IPAddress.Parse("192.169.0.0"))).Should().BeTrue();
        await routes.Any(r => r.Contains(IPAddress.Parse("255.255.255.255"))).Should().BeTrue();
    }

    [Test]
    [Arguments("fc00::/7")]
    [Arguments("192.168.0.0/16,fc00::/7")]
    public async Task GenerateClientConfigContent_TunExclusions_OnMacOS_ShouldAvoidZeroDestinationIpv6Routes(
        string exclusionsCsv)
    {
        var exclusions = exclusionsCsv.Split(',');
        var config = CoreConfigTestFactory.CreateConfigWithTun(ECoreType.Xray, enableIPv6Address: true);
        config.TunModeItem.RouteExcludeAddress = [.. exclusions];
        CoreConfigTestFactory.BindAppManagerConfig(config);

        var node = CoreConfigTestFactory.CreateVmessNode(ECoreType.Xray, "n-main", "main");
        var context = CoreConfigTestFactory.CreateContext(config, node, ECoreType.Xray, hasGlobalIPv6Address: true) with
        {
            IsMacOS = true,
        };

        var generated = GenerateConfig(context);
        var routes = generated.inbounds.Single(i => i.protocol == "tun").settings.autoSystemRoutingTable!
            .Select(IPNetwork.Parse).ToArray();

        await routes.Any(r => r.BaseAddress.Equals(IPAddress.IPv6Any)).Should().BeFalse();
        await routes.Any(r => r.BaseAddress.Equals(IPAddress.Any)).Should().BeFalse();

        if (exclusions.Contains("192.168.0.0/16"))
        {
            await routes.Any(r => r.Contains(IPAddress.Parse("192.168.1.1"))).Should().BeFalse();
        }
        await routes.Any(r => r.Contains(IPAddress.Parse("fc00::1"))).Should().BeFalse();
        await routes.Any(r => r.Contains(IPAddress.Parse("fd12:3456::1"))).Should().BeFalse();
        await routes.Any(r => r.Contains(IPAddress.Parse("::1"))).Should().BeFalse();

        await routes.Any(r => r.Contains(IPAddress.Parse("1.1.1.1"))).Should().BeTrue();
        await routes.Any(r => r.Contains(IPAddress.Parse("100::1"))).Should().BeTrue();
        await routes.Any(r => r.Contains(IPAddress.Parse("2001:4860:4860::8888"))).Should().BeTrue();
        await routes.Any(r => r.Contains(IPAddress.Parse("fe00::1"))).Should().BeTrue();
        await routes.Any(r => r.Contains(IPAddress.Parse("ffff:ffff:ffff:ffff:ffff:ffff:ffff:ffff"))).Should().BeTrue();
    }

    [Test]
    public async Task GenerateClientConfigContent_TunExclusions_OnMacOS_Ipv4OnlyExclusionShouldKeepProtectedIpv6Routes()
    {
        var config = CoreConfigTestFactory.CreateConfigWithTun(ECoreType.Xray, enableIPv6Address: false);
        config.TunModeItem.RouteExcludeAddress = ["192.168.0.0/16"];
        CoreConfigTestFactory.BindAppManagerConfig(config);

        var node = CoreConfigTestFactory.CreateVmessNode(ECoreType.Xray, "n-main", "main");
        var context = CoreConfigTestFactory.CreateContext(config, node, ECoreType.Xray, hasGlobalIPv6Address: true) with
        {
            IsMacOS = true,
        };

        var generated = GenerateConfig(context);
        var routes = generated.inbounds.Single(i => i.protocol == "tun").settings.autoSystemRoutingTable!
            .Select(IPNetwork.Parse).ToArray();

        await routes.Any(r => r.BaseAddress.Equals(IPAddress.Any)).Should().BeFalse();
        await routes.Any(r => r.BaseAddress.Equals(IPAddress.IPv6Any)).Should().BeFalse();
        await routes.Any(r => r.Contains(IPAddress.Parse("2001:4860:4860::8888"))).Should().BeTrue();
    }

    [Test]
    public async Task GenerateClientConfigContent_TunExclusions_OnMacOS_ShouldAllowExcludingAllRoutes()
    {
        var config = CoreConfigTestFactory.CreateConfigWithTun(ECoreType.Xray, enableIPv6Address: true);
        config.TunModeItem.RouteExcludeAddress = ["0.0.0.0/0", "::/0"];
        CoreConfigTestFactory.BindAppManagerConfig(config);

        var node = CoreConfigTestFactory.CreateVmessNode(ECoreType.Xray, "n-main", "main");
        var context = CoreConfigTestFactory.CreateContext(config, node, ECoreType.Xray, hasGlobalIPv6Address: true) with
        {
            IsMacOS = true,
        };

        var generated = GenerateConfig(context);
        var routes = generated.inbounds.Single(i => i.protocol == "tun").settings.autoSystemRoutingTable!;

        await routes.Should().BeEmpty();
    }

    [Test]
    [Arguments(true, false)]
    [Arguments(false, true)]
    public async Task GenerateClientConfigContent_TunExclusions_OnNonMacOS_ShouldKeepZeroBasedPrefix(
        bool isWindows, bool isLinux)
    {
        var config = CoreConfigTestFactory.CreateConfigWithTun(ECoreType.Xray, enableIPv6Address: true);
        config.TunModeItem.RouteExcludeAddress = ["192.168.0.0/16", "fc00::/7"];
        CoreConfigTestFactory.BindAppManagerConfig(config);

        var node = CoreConfigTestFactory.CreateVmessNode(ECoreType.Xray, "n-main", "main");
        var context = CoreConfigTestFactory.CreateContext(config, node, ECoreType.Xray, hasGlobalIPv6Address: true) with
        {
            IsWindows = isWindows,
            IsLinux = isLinux,
        };

        var generated = GenerateConfig(context);
        var routes = generated.inbounds.Single(i => i.protocol == "tun").settings.autoSystemRoutingTable!
            .Select(IPNetwork.Parse).ToArray();

        await routes.Any(r => r.BaseAddress.Equals(IPAddress.Any)).Should().BeTrue();
        await routes.Any(r => r.BaseAddress.Equals(IPAddress.IPv6Any)).Should().BeTrue();
        await routes.Any(r => r.Contains(IPAddress.Parse("192.168.1.1"))).Should().BeFalse();
        await routes.Any(r => r.Contains(IPAddress.Parse("fc00::1"))).Should().BeFalse();
    }
}
