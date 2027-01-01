namespace ServiceLib.Tests.CoreConfig.V2ray;

public class CoreConfigV2rayTunTests : CoreConfigV2rayServiceTestsBase
{
    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task GenerateClientConfigContent_Tun_ShouldKeepRouteOnlyIndependentOfMixed(bool tunRouteOnly)
    {
        var config = CoreConfigTestFactory.CreateConfigWithTun(ECoreType.Xray, enableIPv6Address: false);
        await config.TunModeItem.XrayRouteOnly.Should().BeTrue();
        config.TunModeItem.XrayRouteOnly = tunRouteOnly;
        config.Inbound.First().RouteOnly = !tunRouteOnly;

        var cfg = await GenerateConfig(config);

        await cfg.inbounds.Single(i => i.protocol == "tun").sniffing.routeOnly.Should().BeEqualTo(tunRouteOnly);
        await cfg.inbounds.Single(i => i.protocol == "mixed").sniffing.routeOnly.Should().BeEqualTo(!tunRouteOnly);
    }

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
    [Arguments("26.11.9", false, "allexceptlan")]
    [Arguments("26.12.22", true, "dns,misconfigtun")]
    [Arguments("26.10.1", false, "dns,misconfigtun")]
    public async Task WindowsTun_WfpRespectsVersionAndExclusions(string version, bool exclude, string filters)
    {
        var config = CoreConfigTestFactory.CreateConfigWithTun(ECoreType.Xray, false);
        config.TunModeItem.RouteExcludeAddress = exclude ? ["10.0.0.0/8"] : null;
        CoreConfigTestFactory.BindAppManagerConfig(config);
        var node = CoreConfigTestFactory.CreateVmessNode(ECoreType.Xray);
        var context = CoreConfigTestFactory.CreateContext(config, node, ECoreType.Xray) with
        {
            IsWindows = true,
            CoreVersion = new SemanticVersion(version),
        };

        await CoreManager.ShouldGuardWindowsTun(context).Should().BeTrue();
        await CoreManager.ShouldGuardWindowsTun(context with { IsTunEnabled = false }).Should().BeFalse();
        var settings = GenerateConfig(context).inbounds.Single(i => i.protocol == "tun").settings;
        await settings.autoSystemWfpBlockLeak.Should().BeEquivalentTo(filters.Split(','), StringComparer.Ordinal);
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
    public async Task GenerateClientConfigContent_MacTunExclusion_ShouldKeepDarwinProtectedRoutes()
    {
        var config = CoreConfigTestFactory.CreateConfigWithTun(ECoreType.Xray, enableIPv6Address: false);
        config.TunModeItem.RouteExcludeAddress = ["127.0.0.0/8", "192.168.0.0/16"];
        CoreConfigTestFactory.BindAppManagerConfig(config);

        var node = CoreConfigTestFactory.CreateVmessNode(ECoreType.Xray, "n-main", "main");
        var context = CoreConfigTestFactory.CreateContext(config, node, ECoreType.Xray) with
        {
            IsMacOS = true,
            IsWindows = false,
            IsLinux = false,
        };
        var result = new CoreConfigV2rayService(context).GenerateClientConfigContent();

        await result.Success.Should().BeTrue();
        var cfg = JsonUtils.Deserialize<V2rayConfig>(result.Data!.ToString())!;
        var routes = cfg.inbounds.Single(i => i.protocol == "tun").settings.autoSystemRoutingTable!;
        var networks = routes.Select(IPNetwork.Parse).ToArray();

        await networks.Any(route => route.Contains(IPAddress.Any)).Should().BeFalse();
        await networks.Any(route => route.Contains(IPAddress.Loopback)).Should().BeFalse();
        await networks.Any(route => route.Contains(IPAddress.Parse("192.168.1.1"))).Should().BeFalse();
        await networks.Any(route => route.Contains(IPAddress.Parse("1.1.1.1"))).Should().BeTrue();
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
    public async Task GenerateClientConfigContent_TunRouteExcludeAddress_ShouldIgnoreInvalidAndWhitespaceEntries()
    {
        var config = CoreConfigTestFactory.CreateConfigWithTun(ECoreType.Xray, enableIPv6Address: false);
        config.TunModeItem.RouteExcludeAddress =
        [
            "",
            "   ",
            "not-a-cidr",
            "999.999.999.999/24",
            " 192.168.0.0/16 "
        ];

        var generated = await GenerateConfig(config);
        var tunInbound = generated.inbounds.FirstOrDefault(i => i.protocol == "tun");
        await tunInbound.Should().NotBeNull();

        var routes = tunInbound!.settings.autoSystemRoutingTable.Select(IPNetwork.Parse).ToArray();
        await routes.Any(route => route.Contains(IPAddress.Parse("192.168.1.1"))).Should().BeFalse();
        await routes.Any(route => route.Contains(IPAddress.Parse("1.1.1.1"))).Should().BeTrue();
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task LinuxTun_PrefersTunnelOverMetricZero(bool exclude)
    {
        var config = CoreConfigTestFactory.CreateConfigWithTun(ECoreType.Xray, false);
        config.TunModeItem.RouteExcludeAddress = exclude ? ["10.0.0.0/8"] : null;
        CoreConfigTestFactory.BindAppManagerConfig(config);
        var node = CoreConfigTestFactory.CreateVmessNode(ECoreType.Xray);
        var context = CoreConfigTestFactory.CreateContext(config, node, ECoreType.Xray) with { IsLinux = true };

        var cfg = GenerateConfig(context);
        var routes = cfg.inbounds.Single(i => i.protocol == "tun").settings.autoSystemRoutingTable!;
        await routes.Any(r => r.EndsWith("/0")).Should().BeFalse();
        await routes.Should().Contain("::/1");
        await routes.Should().Contain("8000::/1");
        await routes.Select(IPNetwork.Parse).Any(n => n.Contains(IPAddress.Parse("10.0.0.1"))).Should().BeEqualTo(!exclude);
        await routes.Select(IPNetwork.Parse).Any(n => n.Contains(IPAddress.Parse("192.0.2.1"))).Should().BeTrue();
    }

    [Test]
    public async Task GenerateClientConfigContent_LinuxTun_ShouldDefaultAutoSystemDnsToGatewayOn()
    {
        var config = CoreConfigTestFactory.CreateConfigWithTun(ECoreType.Xray, enableIPv6Address: false);
        CoreConfigTestFactory.BindAppManagerConfig(config);
        var node = CoreConfigTestFactory.CreateVmessNode(ECoreType.Xray, "n-main", "main");
        var context = CoreConfigTestFactory.CreateContext(config, node, ECoreType.Xray) with { IsLinux = true };

        var result = new CoreConfigV2rayService(context).GenerateClientConfigContent();

        await result.Success.Should().BeTrue();
        var cfg = JsonUtils.Deserialize<V2rayConfig>(result.Data!.ToString())!;
        var tunInbound = cfg.inbounds.FirstOrDefault(i => i.protocol == "tun");
        await tunInbound.Should().NotBeNull();
        await tunInbound!.settings.autoSystemDnsToGateway.Should().BeTrue();
    }

    [Test]
    public async Task GenerateClientConfigContent_LinuxTun_ShouldHonorAutoSystemDnsToGatewayDisabled()
    {
        var config = CoreConfigTestFactory.CreateConfigWithTun(ECoreType.Xray, enableIPv6Address: false);
        config.TunModeItem.AutoSystemDnsToGateway = false;
        CoreConfigTestFactory.BindAppManagerConfig(config);
        var node = CoreConfigTestFactory.CreateVmessNode(ECoreType.Xray, "n-main", "main");
        var context = CoreConfigTestFactory.CreateContext(config, node, ECoreType.Xray) with { IsLinux = true };

        var result = new CoreConfigV2rayService(context).GenerateClientConfigContent();

        await result.Success.Should().BeTrue();
        var cfg = JsonUtils.Deserialize<V2rayConfig>(result.Data!.ToString())!;
        var tunInbound = cfg.inbounds.FirstOrDefault(i => i.protocol == "tun");
        await tunInbound.Should().NotBeNull();
        await tunInbound!.settings.autoSystemDnsToGateway.Should().BeFalse();
    }

    [Test]
    public async Task TunIPv6AddressPresets_ShouldUseNonULAGlobalScopePrefixes()
    {
        // RFC 6724 assigns fc00::/7 (ULA) label 13 while ::/0 has label 1; using ULA on a
        // TUN interface that owns ::/0 causes Rule 5 to demote IPv6 below IPv4 on dual-stack hosts.
        var ula = IPNetwork.Parse("fc00::/7");
        var rfc9637 = IPNetwork.Parse("3fff::/20");

        await Global.TunIPv6Address.Should().NotBeEmpty();
        foreach (var cidr in Global.TunIPv6Address)
        {
            var parts = cidr.Split('/');
            var addr = IPAddress.Parse(parts[0]);
            var prefixLength = int.Parse(parts[1]);

            await addr.AddressFamily.Should().BeEqualTo(AddressFamily.InterNetworkV6);
            await prefixLength.Should().BeLessThanOrEqualTo(126);
            await ula.Contains(addr).Should().BeFalse();
            await rfc9637.Contains(addr).Should().BeTrue();
        }
    }
}
