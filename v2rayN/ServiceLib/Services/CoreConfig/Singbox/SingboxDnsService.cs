namespace ServiceLib.Services.CoreConfig;

public partial class CoreConfigSingboxService
{
    private void GenDns()
    {
        try
        {
            var item = context.RawDnsItem;
            if (item is { Enabled: true })
            {
                _customDns = GenDnsCustom(item);
                return;
            }

            GenDnsServers();
            GenDnsRules();
            _coreConfig.dns!.optimistic = context.SimpleDnsItem.ServeStale == true ? true : null;
        }
        catch (Exception ex)
        {
            Logging.SaveLog(_tag, ex);
            throw;
        }
    }

    private void GenDnsServers()
    {
        var simpleDnsItem = context.SimpleDnsItem;
        var finalDns = GenBootstrapDns();

        var directDnsList = ParseDnsAddresses(simpleDnsItem.DirectDNS, Global.DomainDirectDNSAddress.First());
        for (var i = 0; i < directDnsList.Count; i++)
        {
            var directDns = directDnsList[i];
            var tag = string.Format(Global.SingboxDirectDNSTagTemplate, i + 1);
            directDns.tag = tag;
            if (Utils.IsDomain(directDns.server))
            {
                directDns.domain_resolver = Global.SingboxLocalDNSTag;
            }
        }

        var remote = DnsSettingsUtils.ParseRemoteServers(simpleDnsItem.RemoteDNS) ?? throw new JsonException();
        var remoteDnsList = remote.Select(address => ParseDnsAddress(address, Global.ProxyTag)).ToList();
        for (var i = 0; i < remoteDnsList.Count; i++)
        {
            remoteDnsList[i].tag = string.Format(Global.SingboxRemoteDNSTagTemplate, i + 1);
        }

        var hostsDns = new Server4Sbox
        {
            tag = Global.SingboxHostsDNSTag,
            type = "hosts",
            predefined = new(),
        };
        if (simpleDnsItem.AddCommonHosts == true)
        {
            hostsDns.predefined = Global.PredefinedHosts.ToDictionary(kvp => kvp.Key, kvp => kvp.Value.ToList());
        }

        if (simpleDnsItem.UseSystemHosts == true)
        {
            var systemHosts = Utils.GetSystemHosts();
            if (systemHosts is { Count: > 0 })
            {
                foreach (var host in systemHosts)
                {
                    hostsDns.predefined.TryAdd(host.Key, new List<string> { host.Value });
                }
            }
        }

        foreach (var kvp in Utils.ParseHostsToDictionary(simpleDnsItem.Hosts))
        {
            // only allow full match
            // like example.com and full:example.com,
            // but not domain:example.com, keyword:example.com or regex:example.com etc.
            var testRule = new Rule4Sbox();
            if (!ParseV2Domain(kvp.Key, testRule))
            {
                continue;
            }
            if (testRule.domain_keyword?.Count > 0 && !kvp.Key.Contains(':'))
            {
                testRule.domain = testRule.domain_keyword;
                testRule.domain_keyword = null;
            }
            if (testRule.domain?.Count == 1)
            {
                hostsDns.predefined[testRule.domain.First()] = kvp.Value.Where(Utils.IsIpAddress).ToList();
            }
        }

        foreach (var host in hostsDns.predefined)
        {
            if (finalDns.server == host.Key)
            {
                finalDns.domain_resolver = Global.SingboxHostsDNSTag;
            }
            foreach (var directDns in directDnsList.Where(directDns => directDns.server == host.Key))
            {
                directDns.domain_resolver = Global.SingboxHostsDNSTag;
            }
            foreach (var remoteDns in remoteDnsList.Where(remoteDns => remoteDns.server == host.Key))
            {
                remoteDns.domain_resolver = Global.SingboxHostsDNSTag;
            }
        }

        _coreConfig.dns ??= new Dns4Sbox();
        _coreConfig.dns.servers ??= [];
        _coreConfig.dns.servers.AddRange(remoteDnsList);
        _coreConfig.dns.servers.AddRange(directDnsList);
        _coreConfig.dns.servers.Add(hostsDns);

        // fake ip
        if (simpleDnsItem.FakeIP == true)
        {
            var fakeipRange = simpleDnsItem.FakeIPRange.IsNullOrEmpty()
                ? Global.FakeIPRanges.First()
                : simpleDnsItem.FakeIPRange;
            var fakeip = new Server4Sbox
            {
                tag = Global.SingboxFakeDNSTag,
                type = "fakeip",
                inet4_range = fakeipRange,
            };
            if (simpleDnsItem.FakeIPv6 == true && simpleDnsItem.BlockAAAAQuery != true)
            {
                if (!FakeIPUtils.TryParseIPv6Range(simpleDnsItem.FakeIPv6Range, out var range6, out _))
                {
                    throw new ArgumentException("Invalid IPv6 FakeIP range.");
                }
                fakeip.inet6_range = range6;
            }
            _coreConfig.dns.servers.Add(fakeip);
        }
    }

    private Server4Sbox GenBootstrapDns()
    {
        var finalDns = ParseDnsAddresses(context.SimpleDnsItem?.BootstrapDNS, Global.DomainPureIPDNSAddress.First()).First();
        finalDns.tag = Global.SingboxLocalDNSTag;
        _coreConfig.dns ??= new Dns4Sbox();
        _coreConfig.dns.servers ??= [];
        _coreConfig.dns.servers.Add(finalDns);
        return finalDns;
    }

    private void GenDnsRules()
    {
        var simpleDnsItem = context.SimpleDnsItem;
        _coreConfig.dns ??= new Dns4Sbox();
        _coreConfig.dns.rules ??= [];

        var directDnsList = _coreConfig.dns.servers
            .Where(s => s.tag?.StartsWith(Global.SingboxDirectDNSTagPrefix) == true).ToList();
        var remoteDnsList = _coreConfig.dns.servers
            .Where(s => s.tag?.StartsWith(Global.SingboxRemoteDNSTagPrefix) == true).ToList();

        if (simpleDnsItem.BlockBindingQuery == true)
        {
            _coreConfig.dns.rules.Add(new()
            {
                query_type = [64, 65],
                action = "predefined",
                rcode = "NOERROR",
            });
        }

        if (simpleDnsItem.BlockAAAAQuery == true)
        {
            _coreConfig.dns.rules.Add(new()
            {
                query_type = [28],
                action = "predefined",
                rcode = "NOERROR",
            });
        }

        _coreConfig.dns.rules.Add(new()
        {
            preferred_by = [Global.SingboxHostsDNSTag],
            server = Global.SingboxHostsDNSTag,
        });

        if (context.ProtectDomainList.Count > 0)
        {
            AddRules(new Rule4Sbox
            {
                domain = context.ProtectDomainList.ToList(),
            }, new RulesItem
            {
                Id = "protect-domain",
                Enabled = true,
            }, directDnsList);
        }

        AddRules(new Rule4Sbox
        {
            clash_mode = nameof(ERuleMode.Global),
        }, new RulesItem
        {
            Id = "clash-mode-global",
            Enabled = true,
        }, remoteDnsList);
        AddRules(new Rule4Sbox
        {
            clash_mode = nameof(ERuleMode.Direct),
        }, new RulesItem
        {
            Id = "clash-mode-direct",
            Enabled = true,
        }, directDnsList);

        foreach (var kvp in Utils.ParseHostsToDictionary(simpleDnsItem.Hosts))
        {
            var predefined = kvp.Value.First();
            if (predefined.IsNullOrEmpty())
            {
                continue;
            }
            var rule = new Rule4Sbox
            {
                query_type = [1, 5, 28], // A, CNAME and AAAA
                action = "predefined",
                rcode = "NOERROR",
            };
            if (!ParseV2Domain(kvp.Key, rule))
            {
                continue;
            }
            // see: https://xtls.github.io/en/config/dns.html#dnsobject
            // The matching format (domain:, full:, etc.) is the same as the domain
            // in the commonly used Routing System. The difference is that without a prefix,
            // it defaults to using the full: prefix (similar to the common hosts file syntax).
            if (rule.domain_keyword?.Count > 0 && !kvp.Key.Contains(':'))
            {
                rule.domain = rule.domain_keyword;
                rule.domain_keyword = null;
            }
            // example.com #0 -> example.com with NOERROR
            if (predefined.StartsWith('#') && int.TryParse(predefined.AsSpan(1), out var rcode))
            {
                rule.rcode = rcode switch
                {
                    0 => "NOERROR",
                    1 => "FORMERR",
                    2 => "SERVFAIL",
                    3 => "NXDOMAIN",
                    4 => "NOTIMP",
                    5 => "REFUSED",
                    _ => "NOERROR",
                };
            }
            else if (Utils.IsDomain(predefined))
            {
                // example.com CNAME target.com -> example.com with CNAME target.com
                rule.answer = new List<string> { $"*. IN CNAME {predefined}." };
            }
            else if (Utils.IsIpAddress(predefined) && (rule.domain?.Count ?? 0) == 0)
            {
                // not full match, but an IP address, treat it as predefined answer
                if (Utils.IsIpv6(predefined))
                {
                    rule.answer = new List<string> { $"*. IN AAAA {predefined}" };
                }
                else
                {
                    rule.answer = new List<string> { $"*. IN A {predefined}" };
                }
            }
            else
            {
                continue;
            }
            _coreConfig.dns.rules.Add(rule);
        }

        if (simpleDnsItem.FakeIP == true && simpleDnsItem.GlobalFakeIp != false)
        {
            var fakeipFilterRule =
                JsonUtils.Deserialize<Rule4Sbox>(EmbedUtils.GetEmbedText(Global.SingboxFakeIPFilterFileName));
            fakeipFilterRule.invert = true;
            var rule4Fake = new Rule4Sbox
            {
                server = Global.SingboxFakeDNSTag,
                type = "logical",
                mode = "and",
                rewrite_ttl = 1,
                rules =
                [
                    new()
                    {
                        query_type = [1, 28], // A and AAAA
                    },
                    fakeipFilterRule,
                ],
            };

            _coreConfig.dns.rules.Add(rule4Fake);
        }

        var routing = context.RoutingItem;
        var rules = JsonUtils.Deserialize<List<RulesItem>>(routing?.RuleSet) ?? [];
        var catchAll = rules.FirstOrDefault(it => RoutingRuleUtils.IsCatchAllRule(it));
        var useDirectDns = (catchAll?.OutboundTag ?? RoutingRuleUtils.GetFinalOutboundTag(routing)) == Global.DirectTag;
        _coreConfig.dns.final = useDirectDns ? Global.SingboxDirectDNSTag : Global.SingboxRemoteDNSTag;
        var expectedIPCidr = new HashSet<string>();
        var expectedIPsRegions = new HashSet<string>();

        if (!string.IsNullOrEmpty(simpleDnsItem?.DirectExpectedIPs))
        {
            var ipItems = (Utils.String2List(simpleDnsItem.DirectExpectedIPs) ?? [])
                .Select(s => s.Trim())
                .Where(s => !string.IsNullOrEmpty(s))
                .ToHashSet();

            foreach (var ip in ipItems)
            {
                if (ip.StartsWith(Global.GeoIPPrefix, StringComparison.OrdinalIgnoreCase))
                {
                    var region = ip[Global.GeoIPPrefix.Length..];
                    if (string.IsNullOrEmpty(region))
                    {
                        continue;
                    }

                    expectedIPsRegions.Add(region);
                }
                else
                {
                    expectedIPCidr.Add(ip);
                }
            }
        }

        foreach (var item in rules)
        {
            if (!item.Enabled || item.Domain is null || item.Domain.Count == 0)
            {
                continue;
            }

            if (item.RuleType == ERuleType.Routing)
            {
                continue;
            }

            var rule = new Rule4Sbox();
            var validDomains = item.Domain.Count(it => ParseV2Domain(it, rule));
            if (validDomains <= 0)
            {
                continue;
            }

            if (item.OutboundTag == Global.DirectTag)
            {
                Rule4Sbox? rule4ExpectedIPs = null;

                if (expectedIPsRegions.Count > 0 && rule.geosite?.Count > 0)
                {
                    var regionGeosite = rule.geosite.Where(g => expectedIPsRegions.Any(region =>
                        g.EndsWith($"-{region}", StringComparison.OrdinalIgnoreCase)
                        || g.EndsWith($"@{region}", StringComparison.OrdinalIgnoreCase)
                        || g.Equals(region, StringComparison.OrdinalIgnoreCase))).ToList();
                    if (regionGeosite.Count > 0)
                    {
                        rule.geosite.RemoveAll(regionGeosite.Contains);
                        rule4ExpectedIPs = new Rule4Sbox { geosite = regionGeosite };
                    }
                    if (rule.geosite?.Count > 0
                        || rule.domain?.Count > 0
                        || rule.domain_keyword?.Count > 0
                        || rule.domain_regex?.Count > 0
                        || rule.domain_suffix?.Count > 0)
                    {
                        AddRules(rule, item, directDnsList);
                    }
                }
                else
                {
                    AddRules(rule, item, directDnsList);
                }

                if (rule4ExpectedIPs is not null)
                {
                    var expectedRuleList = BuildMultiRules(rule4ExpectedIPs, item, directDnsList);
                    foreach (var expectedRule in
                             expectedRuleList.Where(expectedRule => expectedRule.action == "respond"))
                    {
                        if (expectedIPsRegions.Count > 0)
                        {
                            expectedRule.geoip = expectedIPsRegions.ToList();
                        }
                        if (expectedIPCidr.Count > 0)
                        {
                            expectedRule.ip_cidr = expectedIPCidr.ToList();
                        }
                    }
                    _coreConfig.dns.rules.AddRange(expectedRuleList);
                    var fallbackRemoteRuleList = BuildMultiRules(rule4ExpectedIPs, item, remoteDnsList);
                    if (expectedRuleList.LastOrDefault()?.race == true)
                    {
                        foreach (var fallbackRemoteRule in fallbackRemoteRuleList.Where(fallbackRemoteRule =>
                                     fallbackRemoteRule.action == "evaluate"))
                        {
                            fallbackRemoteRule.speculative = true;
                        }
                    }
                    _coreConfig.dns.rules.AddRange(fallbackRemoteRuleList);
                }
            }
            else if (item.OutboundTag == Global.BlockTag)
            {
                rule.action = "predefined";
                rule.rcode = "NXDOMAIN";
                _coreConfig.dns.rules.Add(rule);
            }
            else
            {
                if (simpleDnsItem.FakeIP == true && simpleDnsItem.GlobalFakeIp == false)
                {
                    var rule4Fake = JsonUtils.DeepCopy(rule);
                    rule4Fake.server = Global.SingboxFakeDNSTag;
                    rule4Fake.query_type = new List<int>
                    {
                        1,
                        28,
                    }; // A and AAAA
                    rule4Fake.rewrite_ttl = 1;
                    _coreConfig.dns.rules.Add(rule4Fake);
                }
                AddRules(rule, item, remoteDnsList);
            }
        }
        if ((!useDirectDns) && simpleDnsItem.FakeIP == true && simpleDnsItem.GlobalFakeIp == false)
        {
            _coreConfig.dns.rules.Add(new()
            {
                server = Global.SingboxFakeDNSTag,
                query_type =
                [
                    1,
                    28,
                ], // A and AAAA
                rewrite_ttl = 1,
            });
        }
        var tempRuleItem = new RulesItem
        {
            Id = $"final-{Utils.GetGuid(false)}",
            Enabled = true,
        };
        AddRules(new(), tempRuleItem, useDirectDns ? directDnsList : remoteDnsList);
        return;

        static List<Rule4Sbox> BuildParallelRules(Rule4Sbox rule, RulesItem item, List<Server4Sbox> dnsList)
        {
            var evaluateRuleList = new List<Rule4Sbox>();
            var racingMatchingRuleList = new List<Rule4Sbox>();
            foreach (var dnsServer in dnsList)
            {
                var dnsServerTag = dnsServer.tag;
                var evaluateRule = JsonUtils.DeepCopy(rule);
                evaluateRule.action = "evaluate";
                var evaluateTag = $"{dnsServerTag}-{item.Id}";
                evaluateRule.tag = evaluateTag;
                evaluateRule.server = dnsServerTag;
                evaluateRuleList.Add(evaluateRule);
                var racingMatchingRule = new Rule4Sbox
                {
                    match_response = evaluateTag,
                    race = true,
                    action = "respond",
                };
                racingMatchingRuleList.Add(racingMatchingRule);
            }
            return [.. evaluateRuleList, .. racingMatchingRuleList];
        }

        static List<Rule4Sbox> BuildSerialRules(Rule4Sbox rule, RulesItem item, List<Server4Sbox> dnsList)
        {
            var ruleList = new List<Rule4Sbox>();
            foreach (var dnsServer in dnsList)
            {
                var dnsServerTag = dnsServer.tag;
                var evaluateRule = JsonUtils.DeepCopy(rule);
                evaluateRule.action = "evaluate";
                var evaluateTag = $"{dnsServerTag}-{item.Id}";
                evaluateRule.tag = evaluateTag;
                evaluateRule.server = dnsServerTag;
                ruleList.Add(evaluateRule);
                var racingMatchingRule = new Rule4Sbox
                {
                    match_response = evaluateTag,
                    action = "respond",
                };
                ruleList.Add(racingMatchingRule);
            }
            return ruleList;
        }

        List<Rule4Sbox> BuildMultiRules(Rule4Sbox rule, RulesItem item, List<Server4Sbox> dnsList)
        {
            return simpleDnsItem.ParallelQuery == true ? BuildParallelRules(rule, item, dnsList) : BuildSerialRules(rule, item, dnsList);
        }

        void AddRules(Rule4Sbox rule, RulesItem item, List<Server4Sbox> dnsList)
        {
            if (dnsList.Count == 1)
            {
                rule.server = dnsList.First().tag;
                _coreConfig.dns.rules.Add(rule);
            }
            else
            {
                var ruleList = BuildMultiRules(rule, item, dnsList);
                _coreConfig.dns.rules.AddRange(ruleList);
            }
        }
    }

    private void GenMinimizedDns()
    {
        GenDnsServers();
        foreach (var server in _coreConfig.dns!.servers.Where(s => !string.IsNullOrEmpty(s.detour)).ToList())
        {
            _coreConfig.dns.servers.Remove(server);
        }
        _coreConfig.dns ??= new();
        _coreConfig.dns.rules ??= [];
        _coreConfig.dns.rules.Clear();
        _coreConfig.dns.final = Global.SingboxDirectDNSTag;
        _coreConfig.route.default_domain_resolver = new()
        {
            server = Global.SingboxDirectDNSTag,
            strategy = GetDefaultDomainResolverStrategy(),
        };
    }

    private JsonObject GenDnsCustom(DNSItem item)
    {
        var content = context.IsTunEnabled ? item.TunDNS : item.NormalDNS;
        if (content.IsNullOrEmpty())
        {
            content = EmbedUtils.GetEmbedText(context.IsTunEnabled ? Global.TunSingboxDNSFileName : Global.DNSSingboxNormalFileName);
        }

        var dns = DnsSettingsUtils.ParseCustom(ECoreType.sing_box, content) ?? throw new JsonException();
        var servers = dns["servers"]!.AsArray();
        var rules = (dns["rules"] ??= new JsonArray()).AsArray();
        var remote = servers.OfType<JsonObject>().FirstOrDefault(s => s["detour"]?.ToString() == Global.ProxyTag
            && s["tag"] != null)?["tag"] ?? dns["final"] ?? servers[0]!["tag"];
        if (remote != null && !rules.Any(r => r?["clash_mode"]?.ToString() == nameof(ERuleMode.Global)))
        {
            rules.Insert(0, new JsonObject { ["server"] = remote.DeepClone(), ["clash_mode"] = nameof(ERuleMode.Global) });
        }

        var local = ParseDnsAddresses(item.DomainDNSAddress, Global.DomainPureIPDNSAddress.First()).First();
        local.tag = Global.SingboxLocalDNSTag;
        for (var i = 1; servers.Any(s => s?["tag"]?.ToString() == local.tag); i++)
        {
            local.tag = $"{Global.SingboxLocalDNSTag}-{i}";
        }
        servers.Add(JsonUtils.SerializeToNode(local));
        _coreConfig.route.default_domain_resolver ??= new();
        _coreConfig.route.default_domain_resolver.server = local.tag;
        if (!rules.Any(r => r?["clash_mode"]?.ToString() == nameof(ERuleMode.Direct)))
        {
            rules.Insert(0, new JsonObject { ["server"] = local.tag, ["clash_mode"] = nameof(ERuleMode.Direct) });
        }
        if (context.ProtectDomainList.Count > 0)
        {
            rules.Insert(0, new JsonObject
            {
                ["server"] = local.tag,
                ["domain"] = JsonUtils.SerializeToNode(context.ProtectDomainList.ToList()),
            });
        }
        return dns;
    }

    private static List<Server4Sbox> ParseDnsAddresses(string? addresses, string defaultAddress)
    {
        var values = addresses?.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries) ?? [];
        if (values.Any(value => !DnsSettingsUtils.IsValidServer(value, ECoreType.sing_box)))
        {
            throw new JsonException();
        }
        return values.DefaultIfEmpty(defaultAddress).Select(it => ParseDnsAddress(it)).ToList();
    }

    private static Server4Sbox ParseDnsAddress(string address, string? detour = null)
    {
        var server = new Server4Sbox
        {
            detour = detour,
        };

        if (address is "local" or "localhost")
        {
            server.type = "local";
            server.detour = null;
            return server;
        }

        var (domain, scheme, port, path) = Utils.ParseUrl(address);

        if (scheme.Equals("dhcp", StringComparison.OrdinalIgnoreCase))
        {
            server.type = "dhcp";
            server.detour = null;
            if ((!domain.IsNullOrEmpty()) && domain != "auto")
            {
                server.Interface = domain;
            }
            return server;
        }

        if (scheme.IsNullOrEmpty())
        {
            // udp dns
            server.type = "udp";
        }
        else
        {
            const string localSuffix = "+local";
            if (scheme.EndsWith(localSuffix, StringComparison.OrdinalIgnoreCase))
            {
                server.detour = null;
                server.type = scheme[..^localSuffix.Length].ToLowerInvariant();
            }
            else
            {
                server.type = scheme.ToLowerInvariant();
            }
        }

        server.server = domain.Trim('[', ']');
        if (port != 0)
        {
            server.server_port = port;
        }
        if (server.type == "https" && !string.IsNullOrEmpty(path) && path != "/")
        {
            server.path = path;
        }
        return server;
    }
}
