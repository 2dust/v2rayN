namespace ServiceLib.Services.CoreConfig;

public partial class CoreConfigV2rayService
{
    private void GenInbounds()
    {
        try
        {
            var listen = "0.0.0.0";
            _coreConfig.inbounds = [];
            var inboundConf = _config.Inbound.First();
            var inbound = BuildInbound(inboundConf, EInboundProtocol.socks);
            var isUsingLocalMixedPort = _node.Address == Global.Loopback && _node.Port == inbound.port;

            if (!context.IsTunEnabled || !isUsingLocalMixedPort)
            {
                _coreConfig.inbounds.Add(inbound);

                if (inboundConf.SecondLocalPortEnabled)
                {
                    var inbound2 = BuildInbound(inboundConf, EInboundProtocol.socks2);
                    _coreConfig.inbounds.Add(inbound2);
                }

                if (inboundConf.AllowLANConn)
                {
                    if (inboundConf.NewPort4LAN)
                    {
                        var inbound3 = BuildInbound(inboundConf, EInboundProtocol.socks3);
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
                var tunInbound =
                    JsonUtils.Deserialize<Inbounds4Ray>(EmbedUtils.GetEmbedText(Global.V2raySampleTunInbound)) ??
                    new Inbounds4Ray();
                tunInbound.settings.name = context.IsMacOS ? $"utun{Random.Shared.Next(99)}" : "xray_tun";
                tunInbound.settings.MTU = context.TunMtu;

                var address = _config.TunModeItem.IPv4Address.NullIfEmpty() ?? Global.TunIPv4Address.First();
                tunInbound.settings.gateway = [address];
                var routeIPv6 = context.RouteIPv6;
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
                tunInbound.sniffing.routeOnly = _config.TunModeItem.XrayRouteOnly;

                if (context.IsWindows && _config.TunModeItem.StrictRoute == true)
                {
                    // The broader WFP filter also covers applications bound to another NIC.
                    // It would block intentional route exclusions, so keep the narrower filters there.
                    tunInbound.settings.autoSystemWfpBlockLeak = context.CoreVersion >= new SemanticVersion(26, 11, 9)
                        && _config.TunModeItem.RouteExcludeAddress is not { Count: > 0 }
                        ? ["allexceptlan"]
                        : ["dns", "misconfigtun"];
                }
                if (context.IsLinux)
                {
                    tunInbound.settings.autoSystemDnsToGateway = _config.TunModeItem.AutoSystemDnsToGateway;
                }

                if (_config.TunModeItem.RouteExcludeAddress is { Count: > 0 })
                {
                    var wholeInternet = IPNetwork2.Parse("0.0.0.0/0");
                    var wholeInternetV6 = IPNetwork2.Parse("::/0");

                    var excludeList = _config.TunModeItem.RouteExcludeAddress
                        .Select(x => IPNetwork2.TryParse(x?.Trim(), out var net) ? net : null)
                        .Where(x => x != null)
                        .ToList();

                    var includeList = new List<IPNetwork2> { wholeInternet };
                    // Xray protects Darwin's default route only for /0. Keep 0/8 out of split IPv4 routes too.
                    if (context.IsMacOS && excludeList.Any(x => x.AddressFamily == AddressFamily.InterNetwork))
                    {
                        excludeList.Add(IPNetwork2.Parse("0.0.0.0/8"));
                    }

                    var includeListV6 = routeIPv6
                        ? new List<IPNetwork2> { wholeInternetV6 }
                        : new List<IPNetwork2>();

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

                if (context.IsLinux)
                {
                    // More specific prefixes win even if the physical default has metric zero.
                    var routes = tunInbound.settings.autoSystemRoutingTable;
                    if (routes.Remove("0.0.0.0/0"))
                    {
                        routes.AddRange(["0.0.0.0/1", "128.0.0.0/1"]);
                    }
                    if (routes.Remove("::/0"))
                    {
                        routes.AddRange(["::/1", "8000::/1"]);
                    }
                    context.LinuxTunRoutes?.AddRange(routes.Select(IPNetwork.Parse));
                }
                _coreConfig.inbounds.Add(tunInbound);
            }
        }
        catch (Exception ex)
        {
            Logging.SaveLog(_tag, ex);
        }
    }

    private Inbounds4Ray BuildInbound(InItem inItem, EInboundProtocol protocol)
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
