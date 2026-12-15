namespace ServiceLib.Services.CoreConfig;

public partial class CoreConfigV2rayService
{
    private static readonly IPNetwork2[] DarwinProtectedDefaultIPv4Routes =
    [
        IPNetwork2.Parse("1.0.0.0/8"),
        IPNetwork2.Parse("2.0.0.0/7"),
        IPNetwork2.Parse("4.0.0.0/6"),
        IPNetwork2.Parse("8.0.0.0/5"),
        IPNetwork2.Parse("16.0.0.0/4"),
        IPNetwork2.Parse("32.0.0.0/3"),
        IPNetwork2.Parse("64.0.0.0/2"),
        IPNetwork2.Parse("128.0.0.0/1"),
    ];

    private static readonly IPNetwork2[] DarwinProtectedDefaultIPv6Routes =
    [
        IPNetwork2.Parse("100::/8"),
        IPNetwork2.Parse("200::/7"),
        IPNetwork2.Parse("400::/6"),
        IPNetwork2.Parse("800::/5"),
        IPNetwork2.Parse("1000::/4"),
        IPNetwork2.Parse("2000::/3"),
        IPNetwork2.Parse("4000::/2"),
        IPNetwork2.Parse("8000::/1"),
    ];

    private void GenInbounds()
    {
        try
        {
            var listen = "0.0.0.0";
            var listenPort = AppManager.Instance.GetLocalPort(EInboundProtocol.socks);
            _coreConfig.inbounds = [];
            var inboundConf = _config.Inbound.First();
            var inbound = BuildInbound(inboundConf, EInboundProtocol.socks, true);
            var isUsingLocalMixedPort = _node.Address == Global.Loopback && _node.Port == listenPort;

            if (!context.IsTunEnabled || !isUsingLocalMixedPort)
            {
                _coreConfig.inbounds.Add(inbound);

                if (inboundConf.SecondLocalPortEnabled)
                {
                    var inbound2 = BuildInbound(inboundConf, EInboundProtocol.socks2, true);
                    _coreConfig.inbounds.Add(inbound2);
                }

                if (inboundConf.AllowLANConn)
                {
                    if (inboundConf.NewPort4LAN)
                    {
                        var inbound3 = BuildInbound(inboundConf, EInboundProtocol.socks3, true);
                        inbound3.listen = listen;
                        _coreConfig.inbounds.Add(inbound3);

                        // auth
                        if (inboundConf.User.IsNotEmpty() && inboundConf.Pass.IsNotEmpty())
                        {
                            inbound3.settings.auth = "password";
                            inbound3.settings.accounts =
                            [
                                new()
                                {
                                    user = inboundConf.User,
                                    pass = inboundConf.Pass,
                                },

                            ];
                        }
                    }
                    else
                    {
                        inbound.listen = listen;
                    }
                }
            }

            if (context.IsTunEnabled)
            {
                if (_config.TunModeItem.Mtu <= 0)
                {
                    _config.TunModeItem.Mtu = Global.TunMtus.First();
                }
                var tunInbound =
                    JsonUtils.Deserialize<Inbounds4Ray>(EmbedUtils.GetEmbedText(Global.V2raySampleTunInbound)) ??
                    new Inbounds4Ray();
                tunInbound.settings.name = context.IsMacOS ? $"utun{Random.Shared.Next(99)}" : "xray_tun";
                tunInbound.settings.MTU = _config.TunModeItem.Mtu;

                var address = _config.TunModeItem.IPv4Address.NullIfEmpty() ?? Global.TunIPv4Address.First();
                tunInbound.settings.gateway = [address];
                // Without ::/0, IPv6 bypasses the tunnel. Skip it only when the host has no global IPv6
                // address and EnableIPv6Address is off; NAT66 hosts have only ULA addresses.
                var routeIPv6 = _config.TunModeItem.EnableIPv6Address || context.HasGlobalIPv6Address;
                tunInbound.settings.autoSystemRoutingTable = routeIPv6
                    ? ["0.0.0.0/0", "::/0"]
                    : ["0.0.0.0/0"];
                if (_config.TunModeItem.EnableIPv6Address == true)
                {
                    var address6 = _config.TunModeItem.IPv6Address.NullIfEmpty() ?? Global.TunIPv6Address.First();
                    tunInbound.settings.gateway.Add(address6);
                }

                var bindInterface = NetworkUtils.GetRealBindInterfaceName(_config.CoreBasicItem.BindInterface);
                if (!bindInterface.IsNullOrEmpty())
                {
                    tunInbound.settings.autoOutboundsInterface = bindInterface;
                }
                tunInbound.sniffing = JsonUtils.DeepCopy(inbound.sniffing);
                // tunInbound.sniffing.routeOnly = inbound.sniffing.routeOnly;
                tunInbound.sniffing.routeOnly = true;

                if (context.IsWindows && _config.TunModeItem.StrictRoute == true)
                {
                    tunInbound.settings.autoSystemWfpBlockLeak = ["dns", "misconfigtun"];
                }
                if (context.IsLinux)
                {
                    tunInbound.settings.autoSystemDnsToGateway = true;
                }

                if (_config.TunModeItem.RouteExcludeAddress is { Count: > 0 })
                {
                    var excludeList = _config.TunModeItem.RouteExcludeAddress.Select(IPNetwork2.Parse)
                        .Where(x => x != null).ToList();

                    // Xray on Darwin only expands /0 into protected non-zero prefixes. Subtracting
                    // exclusions from those prefixes prevents non-/0 zero-destination routes (such as
                    // 0.0.0.0/1 or ::/1) that break IP_BOUND_IF/IPV6_BOUND_IF lookups without a scoped default.
                    List<IPNetwork2> includeList = context.IsMacOS
                        ? [.. DarwinProtectedDefaultIPv4Routes]
                        : [IPNetwork2.Parse("0.0.0.0/0")];
                    List<IPNetwork2> includeListV6 = !routeIPv6
                        ? []
                        : context.IsMacOS
                            ? [.. DarwinProtectedDefaultIPv6Routes]
                            : [IPNetwork2.Parse("::/0")];

                    foreach (var exclude in excludeList)
                    {
                        var temp = new List<IPNetwork2>();
                        if (exclude.AddressFamily == AddressFamily.InterNetwork)
                        {
                            foreach (var net in includeList)
                            {
                                temp.AddRange(net.Subtract(exclude));
                            }
                            includeList = temp;
                        }
                        else if (exclude.AddressFamily == AddressFamily.InterNetworkV6)
                        {
                            foreach (var net in includeListV6)
                            {
                                temp.AddRange(net.Subtract(exclude));
                            }
                            includeListV6 = temp;
                        }
                    }

                    includeList = IPNetwork2.Supernet(includeList.ToArray()).ToList();
                    includeListV6 = IPNetwork2.Supernet(includeListV6.ToArray()).ToList();

                    tunInbound.settings.autoSystemRoutingTable = includeList.Select(x => x.ToString())
                        .Concat(includeListV6.Select(x => x.ToString())).ToList();
                }

                _coreConfig.inbounds.Add(tunInbound);
            }
        }
        catch (Exception ex)
        {
            Logging.SaveLog(_tag, ex);
        }
    }

    private Inbounds4Ray BuildInbound(InItem inItem, EInboundProtocol protocol, bool bSocks)
    {
        var result = EmbedUtils.GetEmbedText(Global.V2raySampleInbound);
        if (result.IsNullOrEmpty())
        {
            return new();
        }

        var inbound = JsonUtils.Deserialize<Inbounds4Ray>(result);
        if (inbound == null)
        {
            return new();
        }
        inbound.tag = protocol.ToString();
        inbound.port = inItem.LocalPort + (int)protocol;
        inbound.protocol = nameof(EInboundProtocol.mixed);
        inbound.settings.udp = inItem.UdpEnabled;
        inbound.sniffing.enabled = inItem.SniffingEnabled;
        inbound.sniffing.destOverride = inItem.DestOverride;
        inbound.sniffing.routeOnly = inItem.RouteOnly;

        if (_config.SimpleDNSItem.FakeIP == true)
        {
            if (inbound.sniffing.enabled == true)
            {
                // Ensure destOverride contains "fakedns" if FakeIP is enabled
                inbound.sniffing.destOverride ??= [];
                if (!inbound.sniffing.destOverride.Contains("fakedns"))
                {
                    inbound.sniffing.destOverride.Add("fakedns");
                }
            }
            else
            {
                inbound.sniffing = new()
                {
                    enabled = true,
                    destOverride = ["fakedns"],
                    metadataOnly = true,
                };
            }
        }

        return inbound;
    }
}
