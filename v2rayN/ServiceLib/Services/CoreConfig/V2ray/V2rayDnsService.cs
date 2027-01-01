namespace ServiceLib.Services.CoreConfig;

public partial class CoreConfigV2rayService
{
    private void GenDns()
    {
        if (context.ForwardDnsToProfile)
        {
            _coreConfig.dns = new JsonObject
            {
                ["servers"] = new JsonArray($"tcp://{Global.Loopback}:53"),
                ["tag"] = Global.DnsTag,
                ["disableCache"] = true,
                ["useSystemHosts"] = false,
            };
            _coreConfig.routing.rules.Insert(0, new()
            {
                inboundTag = [Global.DnsTag],
                outboundTag = Global.ProxyTag,
            });
            return;
        }

        try
        {
            var item = context.RawDnsItem;
            if (item is { Enabled: true })
            {
                GenDnsCustom();

                if (_coreConfig.routing.domainStrategy != Global.IPIfNonMatch)
                {
                    return;
                }

                // DNS routing
                var dnsNode = JsonUtils.SerializeToNode(_coreConfig.dns);
                if (dnsNode is not JsonObject dnsObj)
                {
                    return;
                }

                dnsObj["tag"] = Global.DnsTag;
                _coreConfig.dns = dnsObj;
                _coreConfig.routing.rules.Add(new RulesItem4Ray
                {
                    inboundTag = [Global.DnsTag],
                    outboundTag = Global.ProxyTag,
                });
                return;
            }
            var simpleDnsItem = context.SimpleDnsItem;
            var dnsItem = new Dns4Ray();

            var strategy4Freedom = simpleDnsItem.Strategy4Freedom ?? Global.AsIs;
            //Outbound Freedom domainStrategy
            if (strategy4Freedom.IsNotEmpty() && strategy4Freedom != Global.AsIs)
            {
                var outbound = _coreConfig.outbounds.FirstOrDefault(t => t is { protocol: "freedom", tag: Global.DirectTag });
                if (outbound != null)
                {
                    FillSockoptDomainStrategy(outbound, strategy4Freedom);
                }
            }

            var strategy4Proxy = simpleDnsItem.Strategy4Proxy ?? Global.AsIs;
            //Outbound Proxy domainStrategy
            if (strategy4Proxy.IsNotEmpty() && strategy4Proxy != Global.AsIs)
            {
                var xraySupportConfigTypeNames = Global.XraySupportConfigType
                        .Select(x => x == EConfigType.Hysteria2 ? "hysteria" : Global.ProtocolTypes[x])
                        .ToHashSet();
                _coreConfig.outbounds
                    .Where(t => xraySupportConfigTypeNames.Contains(t.protocol))
                    .ToList()
                    .ForEach(outbound => outbound.targetStrategy = strategy4Proxy);
            }

            var strategy4DialProxy = simpleDnsItem.Strategy4ProxyDial ?? Global.AsIs;
            //Outbound DialProxy domainStrategy
            if (strategy4DialProxy.IsNotEmpty() && strategy4DialProxy != Global.AsIs)
            {
                var xraySupportConfigTypeNames = Global.XraySupportConfigType
                        .Select(x => x == EConfigType.Hysteria2 ? "hysteria" : Global.ProtocolTypes[x])
                        .ToHashSet();
                _coreConfig.outbounds
                    .Where(t => xraySupportConfigTypeNames.Contains(t.protocol))
                    .ToList()
                    .ForEach(outbound =>
                    {
                        FillSockoptDomainStrategy(outbound, strategy4DialProxy);
                    });
            }

            var plan = BuildDnsRoutingPlan(simpleDnsItem);
            var fakeIPMatchDomain = BuildFakeIPMatchDomain(plan, simpleDnsItem);
            if (fakeIPMatchDomain.Count > 0)
            {
                GenFakeDns(simpleDnsItem);
            }

            FillDnsServers(dnsItem, plan, fakeIPMatchDomain);
            FillDnsHosts(dnsItem);

            dnsItem.disableFallbackIfMatch = true;
            dnsItem.serveStale = simpleDnsItem.ServeStale is true ? true : null;
            dnsItem.enableParallelQuery = simpleDnsItem.ParallelQuery is true ? true : null;

            if (simpleDnsItem.BlockAAAAQuery == true)
            {
                dnsItem.queryStrategy = "UseIPv4";
            }

            // DNS routing
            var finalRule = BuildFinalRule(false);
            dnsItem.tag = Global.DnsTag;
            _coreConfig.routing.rules.Insert(0, new()
            {
                inboundTag = [Global.DnsTag],
                outboundTag = finalRule.outboundTag,
                balancerTag = finalRule.balancerTag,
            });
            _coreConfig.routing.rules.Insert(0, new()
            {
                inboundTag = [Global.DirectDnsTag],
                outboundTag = Global.DirectTag,
            });

            _coreConfig.dns = (JsonObject)JsonUtils.SerializeToNode(dnsItem);
        }
        catch (Exception ex)
        {
            Logging.SaveLog(_tag, ex);
        }
    }

    private void GenFakeDns(SimpleDNSItem simpleDnsItem)
    {
        var fakeipRange = simpleDnsItem.FakeIPRange.IsNullOrEmpty() ? Global.FakeIPRanges.First() : simpleDnsItem.FakeIPRange;
        var poolSize = 65535L;
        try
        {
            var fakeipNetwork = IPNetwork2.Parse(fakeipRange);
            var totalIPs = fakeipNetwork.Total;
            // see https://github.com/XTLS/Xray-core/blob/6e3322d219140a025285ded1114fe17a5edb74d8/app/dns/fakedns/fake.go#L88
            // if math.Log2(float64(lruSize)) >= float64(rooms) { return errors.New("LRU size is bigger than subnet size").AtError() }
            totalIPs -= 1;
            if (totalIPs > 0)
            {
                poolSize = (totalIPs >= long.MaxValue) ? long.MaxValue : (long)totalIPs;
            }
        }
        catch
        {
            // Ignore
        }
        var fakeDns = new FakeDns4Ray
        {
            ipPool = fakeipRange,
            poolSize = poolSize,
        };
        _coreConfig.fakedns = JsonUtils.SerializeToNode(fakeDns);
        if (simpleDnsItem.FakeIPv6 == true && simpleDnsItem.BlockAAAAQuery != true)
        {
            if (!FakeIPUtils.TryParseIPv6Range(simpleDnsItem.FakeIPv6Range, out var range6, out var poolSize6))
            {
                throw new ArgumentException("Invalid IPv6 FakeIP range.");
            }
            _coreConfig.fakedns = new JsonArray(
                _coreConfig.fakedns,
                JsonUtils.SerializeToNode(new FakeDns4Ray { ipPool = range6, poolSize = poolSize6 }));
        }
    }

    /// <summary>
    /// Side-effect free result of parsing the configured DNS servers and routing rules.
    /// </summary>
    private sealed class DnsRoutingPlan
    {
        public List<string> DirectDns { get; init; } = [];
        public List<string> RemoteDns { get; init; } = [];
        public List<string> BootstrapDns { get; init; } = [];
        public HashSet<string> DnsServerDomains { get; } = new(StringComparer.OrdinalIgnoreCase);
        public HashSet<string> DirectDomainList { get; } = new(StringComparer.OrdinalIgnoreCase);
        public HashSet<string> DirectGeositeList { get; } = new(StringComparer.OrdinalIgnoreCase);
        public HashSet<string> ProxyDomainList { get; } = new(StringComparer.OrdinalIgnoreCase);
        public HashSet<string> ProxyGeositeList { get; } = new(StringComparer.OrdinalIgnoreCase);
        public HashSet<string> ExpectedDomainList { get; } = new(StringComparer.OrdinalIgnoreCase);
        public HashSet<string> ExpectedIPs { get; } = new(StringComparer.OrdinalIgnoreCase);
        public HashSet<string> ExpectedRegions { get; } = new(StringComparer.OrdinalIgnoreCase);
        public bool UseDirectDns { get; set; }
    }

    private DnsRoutingPlan BuildDnsRoutingPlan(SimpleDNSItem simpleDnsItem)
    {
        var plan = new DnsRoutingPlan
        {
            DirectDns = ParseDnsAddresses(simpleDnsItem.DirectDNS, Global.DomainDirectDNSAddress.First()),
            RemoteDns = ParseDnsAddresses(simpleDnsItem.RemoteDNS, Global.DomainRemoteDNSAddress.First()),
            BootstrapDns = ParseDnsAddresses(simpleDnsItem.BootstrapDNS, Global.DomainPureIPDNSAddress.First()),
        };

        // The domain of a DNS server has to be resolved by the bootstrap servers, so gather
        // them from every configured server address in a single pass.
        foreach (var dns in plan.DirectDns.Concat(plan.RemoteDns))
        {
            if (IPAddress.TryParse(dns, out _))
            {
                continue;
            }
            var (domain, _, _, _) = Utils.ParseUrl(dns);
            if (domain != "localhost" && Utils.IsDomain(domain))
            {
                plan.DnsServerDomains.Add($"full:{domain}");
            }
        }

        foreach (var ip in (Utils.String2List(simpleDnsItem.DirectExpectedIPs) ?? [])
                     .Select(s => s.Trim())
                     .Where(s => s.IsNotEmpty()))
        {
            plan.ExpectedIPs.Add(ip);
        }

        foreach (var region in plan.ExpectedIPs
                     .Where(ip => ip.StartsWith(Global.GeoIPPrefix, StringComparison.OrdinalIgnoreCase))
                     .Select(ip => ip[Global.GeoIPPrefix.Length..])
                     .Where(region => region.IsNotEmpty()))
        {
            plan.ExpectedRegions.Add(region);
        }

        var rules = JsonUtils.Deserialize<List<RulesItem>>(context.RoutingItem?.RuleSet) ?? [];
        // The core stops at the first matching rule, so only the first catch-all rule
        // decides whether the default DNS path goes direct.
        var catchAll = rules.FirstOrDefault(it => RoutingRuleUtils.IsCatchAllRule(it));
        plan.UseDirectDns = (catchAll?.OutboundTag
            ?? RoutingRuleUtils.GetFinalOutboundTag(context.RoutingItem)) == Global.DirectTag;
        CollectRoutingDomains(rules, plan);

        return plan;
    }

    private static HashSet<string> BuildFakeIPMatchDomain(DnsRoutingPlan plan, SimpleDNSItem simpleDnsItem)
    {
        var fakeIPMatchDomain = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (simpleDnsItem.FakeIP != true)
        {
            return fakeIPMatchDomain;
        }

        fakeIPMatchDomain.UnionWith(plan.ProxyDomainList);
        fakeIPMatchDomain.UnionWith(plan.ProxyGeositeList);
        if (simpleDnsItem.GlobalFakeIp != false)
        {
            fakeIPMatchDomain.UnionWith(plan.DirectDomainList);
            fakeIPMatchDomain.UnionWith(plan.DirectGeositeList);
            fakeIPMatchDomain.UnionWith(plan.ExpectedDomainList);
        }
        return fakeIPMatchDomain;
    }

    private static void CollectRoutingDomains(List<RulesItem> rules, DnsRoutingPlan plan)
    {
        // A domain keeps the classification of the first (highest priority) rule mentioning it.
        var classifiedDomains = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var rule in rules)
        {
            if (!rule.Enabled || rule.Domain is not { Count: > 0 })
            {
                continue;
            }

            if (rule.RuleType == ERuleType.Routing || rule.OutboundTag == Global.BlockTag)
            {
                continue;
            }

            var isDirect = rule.OutboundTag == Global.DirectTag;
            foreach (var domain in rule.Domain)
            {
                if (domain.StartsWith('#'))
                {
                    continue;
                }

                var normalizedDomain = domain.Replace(Global.RoutingRuleComma, ",");
                if (!classifiedDomains.Add(normalizedDomain))
                {
                    continue;
                }

                if (IsGeositeDomain(normalizedDomain))
                {
                    if (!isDirect)
                    {
                        plan.ProxyGeositeList.Add(normalizedDomain);
                    }
                    else if (plan.ExpectedRegions.Any(region => IsExpectedRegionDomain(normalizedDomain, region)))
                    {
                        plan.ExpectedDomainList.Add(normalizedDomain);
                    }
                    else
                    {
                        plan.DirectGeositeList.Add(normalizedDomain);
                    }
                }
                else if (isDirect)
                {
                    plan.DirectDomainList.Add(normalizedDomain);
                }
                else
                {
                    plan.ProxyDomainList.Add(normalizedDomain);
                }
            }
        }
    }

    private static bool IsGeositeDomain(string domain)
    {
        return domain.StartsWith(Global.GeoSitePrefix) || domain.StartsWith("ext:");
    }

    private static bool IsExpectedRegionDomain(string domain, string region)
    {
        return domain.EndsWith($"-{region}", StringComparison.OrdinalIgnoreCase)
               || domain.EndsWith($"@{region}", StringComparison.OrdinalIgnoreCase)
               || string.Equals(domain, Global.GeoSitePrefix + region, StringComparison.OrdinalIgnoreCase);
    }

    private static List<string> ParseDnsAddresses(string? dnsInput, string defaultAddress)
    {
        var addresses = (Utils.String2List(dnsInput) ?? [])
            .Select(addr => addr.Trim())
            .Where(addr => addr.IsNotEmpty())
            .Select(addr => addr.StartsWith("dhcp", StringComparison.OrdinalIgnoreCase) ? "localhost" : addr)
            .Distinct()
            .ToList();
        return addresses.Count > 0 ? addresses : [defaultAddress];
    }

    /// <summary>
    /// Builds the DNS servers of the generated config. FakeDNS is decided by the caller.
    /// </summary>
    private void FillDnsServers(Dns4Ray dnsItem, DnsRoutingPlan plan, HashSet<string> fakeIPMatchDomain)
    {
        var servers = new List<DnsServer4Ray>();

        if (plan.DnsServerDomains.Count > 0)
        {
            AddDnsServers(plan.BootstrapDns, plan.DnsServerDomains);
        }
        if (context.ProtectDomainList.Count > 0)
        {
            AddDnsServers(plan.DirectDns, context.ProtectDomainList, true);
        }
        if (fakeIPMatchDomain.Count > 0)
        {
            servers.Add(new()
            {
                address = "fakedns",
                domains = fakeIPMatchDomain.ToList(),
            });
        }

        AddDnsServers(plan.RemoteDns, plan.ProxyDomainList);
        AddDnsServers(plan.DirectDns, plan.DirectDomainList, true);
        AddDnsServers(plan.RemoteDns, plan.ProxyGeositeList);
        AddDnsServers(plan.DirectDns, plan.DirectGeositeList, true);
        AddDnsServers(plan.DirectDns, plan.ExpectedDomainList, true, false, plan.ExpectedIPs);
        AddDnsServers(plan.RemoteDns, plan.ExpectedDomainList);

        if (plan.UseDirectDns)
        {
            AddDnsServers(plan.DirectDns, null, true, skipFallback: false);
        }

        dnsItem.servers = servers.Select(s => JsonUtils.SerializeToNode(s)!).ToList();
        if (!plan.UseDirectDns)
        {
            // The trailing default servers stay as plain addresses.
            dnsItem.servers.AddRange(JsonUtils.SerializeToArray(plan.RemoteDns)!);
        }
        return;

        void AddDnsServers(List<string> dnsAddresses, HashSet<string>? domains, bool isDirectDns = false,
            bool finalQuery = true, HashSet<string>? expectedIPs = null, bool skipFallback = true)
        {
            if (domains is { Count: 0 })
            {
                return;
            }

            for (var i = 0; i < dnsAddresses.Count; i++)
            {
                var dnsServer = CreateDnsServer(dnsAddresses[i], domains, expectedIPs);
                dnsServer.tag = isDirectDns ? Global.DirectDnsTag : null;
                dnsServer.finalQuery = finalQuery && i == dnsAddresses.Count - 1 ? true : null;
                dnsServer.skipFallback = skipFallback;
                servers.Add(dnsServer);
            }
        }

        static DnsServer4Ray CreateDnsServer(string dnsAddress, HashSet<string>? domains, HashSet<string>? expectedIPs = null)
        {
            string addressFinal;
            int? portFinal = null;
            if (IPAddress.TryParse(dnsAddress, out _))
            {
                // Bare IPs (including bare IPv6) must not go through URL parsing, otherwise the
                // last colon group of an IPv6 address could be taken as a port.
                addressFinal = dnsAddress;
            }
            else
            {
                var (domain, scheme, port, _) = Utils.ParseUrl(dnsAddress);
                addressFinal = dnsAddress;
                if (scheme.IsNullOrEmpty() || scheme.StartsWith("udp", StringComparison.OrdinalIgnoreCase))
                {
                    addressFinal = domain;
                    portFinal = port > 0 ? port : null;
                }
                else if (scheme.StartsWith("tcp", StringComparison.OrdinalIgnoreCase))
                {
                    addressFinal = scheme + "://" + domain;
                    portFinal = port > 0 ? port : null;
                }
            }

            return new DnsServer4Ray
            {
                address = addressFinal,
                port = portFinal,
                skipFallback = true,
                domains = domains is { Count: > 0 } ? domains.ToList() : null,
                expectedIPs = expectedIPs is { Count: > 0 } ? expectedIPs.ToList() : null,
            };
        }
    }

    private void FillDnsHosts(Dns4Ray dnsItem)
    {
        var simpleDNSItem = context.SimpleDnsItem;
        if (simpleDNSItem.AddCommonHosts == false && simpleDNSItem.UseSystemHosts == false && simpleDNSItem.Hosts.IsNullOrEmpty())
        {
            return;
        }
        dnsItem.hosts ??= new Dictionary<string, JsonNode>();
        if (simpleDNSItem.AddCommonHosts == true)
        {
            dnsItem.hosts = Global.PredefinedHosts.ToDictionary(
                kvp => kvp.Key,
                kvp => (JsonNode)JsonUtils.SerializeToArray(kvp.Value)
            );
        }

        if (simpleDNSItem.UseSystemHosts == true)
        {
            var systemHosts = Utils.GetSystemHosts();
            var normalHost = dnsItem.hosts;

            if (normalHost != null && systemHosts?.Count > 0)
            {
                foreach (var host in systemHosts)
                {
                    normalHost.TryAdd(host.Key, JsonUtils.SerializeToArray(new List<string> { host.Value }));
                }
            }
        }

        foreach (var kvp in Utils.ParseHostsToDictionary(simpleDNSItem.Hosts))
        {
            dnsItem.hosts[kvp.Key] = JsonUtils.SerializeToArray(kvp.Value);
        }
    }

    private void GenDnsCustom()
    {
        try
        {
            var item = context.RawDnsItem;
            var customDNS = context.IsTunEnabled ? item?.TunDNS : item?.NormalDNS;
            var domainStrategy4Freedom = item?.DomainStrategy4Freedom;
            if (customDNS.IsNullOrEmpty())
            {
                customDNS = EmbedUtils.GetEmbedText(Global.DNSV2rayNormalFileName);
            }

            //Outbound Freedom domainStrategy
            if (domainStrategy4Freedom.IsNotEmpty())
            {
                var outbound = _coreConfig.outbounds.FirstOrDefault(t => t is { protocol: "freedom", tag: Global.DirectTag });
                if (outbound != null)
                {
                    outbound.streamSettings ??= new();
                    outbound.streamSettings.sockopt ??= new();
                    outbound.streamSettings.sockopt.domainStrategy = domainStrategy4Freedom;
                }
            }

            var node = JsonUtils.ParseJson(customDNS);
            if (node is not JsonObject obj)
            {
                List<string> servers = [];
                var arrDNS = customDNS.Split(',');
                foreach (var str in arrDNS)
                {
                    servers.Add(str);
                }
                obj = new JsonObject { ["servers"] = JsonUtils.SerializeToNode(servers) };
            }

            // Append to dns settings
            if (item.UseSystemHosts)
            {
                var systemHosts = Utils.GetSystemHosts();
                if (systemHosts.Count > 0)
                {
                    var normalHost1 = obj["hosts"];
                    if (normalHost1 != null)
                    {
                        foreach (var host in systemHosts)
                        {
                            if (normalHost1[host.Key] != null)
                            {
                                continue;
                            }

                            normalHost1[host.Key] = host.Value;
                        }
                    }
                }
            }
            var normalHost = obj["hosts"];
            if (normalHost != null)
            {
                foreach (var hostProp in normalHost.AsObject().ToList())
                {
                    if (hostProp.Value is JsonValue value && value.TryGetValue<string>(out var ip))
                    {
                        normalHost[hostProp.Key] = new JsonArray(ip);
                    }
                }
            }

            FillDnsDomainsCustom(obj);

            _coreConfig.dns = obj;
        }
        catch (Exception ex)
        {
            Logging.SaveLog(_tag, ex);
        }
    }

    private void FillDnsDomainsCustom(JsonNode dns)
    {
        var servers = dns["servers"];
        if (servers == null)
        {
            return;
        }

        var domainList = context.ProtectDomainList;
        if (domainList.Count <= 0)
        {
            return;
        }

        var dnsItem = context.RawDnsItem;
        var dnsServer = new DnsServer4Ray()
        {
            address = string.IsNullOrEmpty(dnsItem?.DomainDNSAddress) ? Global.DomainPureIPDNSAddress.FirstOrDefault() : dnsItem?.DomainDNSAddress,
            skipFallback = true,
            domains = domainList.ToList(),
        };
        servers.AsArray().Add(JsonUtils.SerializeToNode(dnsServer));
    }

    private void FillSockoptDomainStrategy(Outbounds4Ray outbound, string? domainStrategy, bool skipHappyEyeballs = false)
    {
        if (domainStrategy.IsNullOrEmpty())
        {
            return;
        }
        outbound.streamSettings ??= new();
        outbound.streamSettings.sockopt ??= new();
        var sockopt = outbound.streamSettings.sockopt;
        sockopt.domainStrategy = domainStrategy;

        if (skipHappyEyeballs || _config.SimpleDNSItem.EnableHappyEyeballs != true)
        {
            return;
        }
        var happyEyeballsItem = _config.HappyEyeballs4RayItem;
        sockopt.happyEyeballs ??= new();
        var happyEyeballs = sockopt.happyEyeballs;
        happyEyeballs.tryDelayMs = happyEyeballsItem.TryDelayMs;
        happyEyeballs.prioritizeIPv6 = happyEyeballsItem.PrioritizeIPv6;
        happyEyeballs.interleave = happyEyeballsItem.Interleave;
        happyEyeballs.maxConcurrentTry = happyEyeballsItem.MaxConcurrentTry;
    }

    internal void ApplyDnsToProfile(JsonObject profile)
    {
        // Generate only DNS. Deserializing a custom profile into V2rayConfig would
        // discard extension fields and copying generated routes would assume our tags.
        _coreConfig = new() { outbounds = [], routing = new() { rules = [], domainStrategy = Global.AsIs } };
        GenDns();
        var dns = _coreConfig.dns ?? throw new JsonException();
        profile["dns"] = dns;
        if (_coreConfig.fakedns != null)
        {
            profile["fakedns"] ??= _coreConfig.fakedns;
        }

        var outbounds = profile["outbounds"]!.AsArray();
        var candidates = outbounds.OfType<JsonObject>().Where(o => !CustomProfileDns.IsXrayDnsOutbound(o)).ToList();
        var proxy = candidates.FirstOrDefault(o => o["tag"]?.ToString() == Global.ProxyTag) ?? candidates.FirstOrDefault();
        if (proxy == null)
        {
            throw new JsonException();
        }
        var route = profile["routing"] ??= new JsonObject();
        var rules = (route["rules"] ??= new JsonArray()).AsArray();
        var inbounds = profile["inbounds"] as JsonArray ?? [];
        var dnsTag = CustomProfileDns.UniqueTag(inbounds, dns["tag"]?.ToString().NullIfEmpty() ?? Global.DnsTag);
        dns["tag"] = dnsTag;
        // Keep upstream DNS (including plain port 53) out of client interception rules.
        AddDnsRoute(dnsTag, proxy);
        if (dns["servers"] is JsonArray servers)
        {
            var directServers = servers.OfType<JsonObject>().Where(s => s["tag"]?.ToString() == Global.DirectDnsTag).ToList();
            if (directServers.Count > 0)
            {
                var directTag = CustomProfileDns.UniqueTag(inbounds, Global.DirectDnsTag);
                foreach (var server in directServers)
                {
                    server["tag"] = directTag;
                }
                var direct = candidates.FirstOrDefault(o => o["tag"]?.ToString() == Global.DirectTag) ?? proxy;
                AddDnsRoute(directTag, direct);
            }
        }

        void AddDnsRoute(string tag, JsonObject outbound)
        {
            rules.Insert(0, new JsonObject
            {
                ["type"] = "field",
                ["inboundTag"] = new JsonArray(tag),
                ["outboundTag"] = CustomProfileDns.EnsureTag(outbound, outbounds, "v2rayn-proxy"),
            });
        }
    }

    private static void ForwardDnsQueries(JsonObject config)
    {
        // Pass the wire query to the profile, including HTTPS, TXT and other types
        // that Xray's built-in IP resolver would otherwise answer with an empty reply.
        foreach (var outbound in config["outbounds"]!.AsArray().OfType<JsonObject>()
                     .Where(o => o["protocol"]?.ToString() == "dns" && o["tag"]?.ToString() == Global.DnsOutboundTag))
        {
            outbound["settings"] = new JsonObject
            {
                ["rewriteNetwork"] = "tcp",
                ["rewriteAddress"] = Global.Loopback,
                ["rewritePort"] = 53,
                ["rules"] = new JsonArray(new JsonObject { ["action"] = "direct" }),
            };
            outbound["streamSettings"] = new JsonObject
            {
                ["sockopt"] = new JsonObject { ["dialerProxy"] = Global.ProxyTag },
            };
        }
    }
}
