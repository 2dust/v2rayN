namespace ServiceLib.Services.CoreConfig;

public partial class CoreConfigSingboxService
{
    private void GenRouting()
    {
        try
        {
            _coreConfig.route.final = Global.ProxyTag;
            var simpleDnsItem = context.SimpleDnsItem;

            var defaultDomainResolverTag = Global.SingboxDirectDNSTag;
            var dialDnsStrategy = GetDefaultDomainResolverStrategy();

            var rawDNSItem = context.RawDnsItem;
            if (rawDNSItem is { Enabled: true })
            {
                defaultDomainResolverTag = Global.SingboxLocalDNSTag;
            }
            else if (!simpleDnsItem.Strategy4Freedom.IsNullOrEmpty())
            {
                var directOutbound = _coreConfig.outbounds.FirstOrDefault(o => o.tag == Global.DirectTag);
                directOutbound?.domain_resolver = new()
                {
                    server = defaultDomainResolverTag,
                    strategy = Utils.DomainStrategy4Sbox(simpleDnsItem.Strategy4Freedom),
                };
            }
            _coreConfig.route.default_domain_resolver = new()
            {
                server = defaultDomainResolverTag,
                strategy = dialDnsStrategy
            };

            if (context.IsTunEnabled)
            {
                _coreConfig.route.auto_detect_interface = true;

                var tunRules = JsonUtils.Deserialize<List<Rule4Sbox>>(EmbedUtils.GetEmbedText(Global.TunSingboxRulesFileName));
                if (tunRules != null)
                {
                    _coreConfig.route.rules.AddRange(tunRules);
                }

                // Traffic addressed to the TUN interface's own addresses must never reach an
                // outbound. auto_route hijacks the default route, so `direct` writes such a
                // packet straight back into the TUN, which hands it to the outbound again -
                // an infinite loop that pins a CPU core. Drop instead of rejecting so no
                // ICMP unreachable is generated back towards the same addresses.
                //
                // Match each address on its own, not the prefix it carries. On Linux sing-tun
                // registers Inet4Address[0].Addr().Next() with systemd-resolved as a "~." DNS
                // upstream, and every prefix offered here is a /30 or /126, so carrying the
                // prefix through would cover that resolver address too and drop every system
                // name lookup along with the loop.
                var tunAddresses = _coreConfig.inbounds.FirstOrDefault(i => i.type == "tun")?.address;
                if (tunAddresses?.Count > 0)
                {
                    _coreConfig.route.rules.Add(new()
                    {
                        ip_cidr = [.. tunAddresses.Select(ToSingleAddressPrefix)],
                        action = "reject",
                        method = "drop",
                    });
                }

                var lstDirectExe = BuildRoutingDirectExe();
                if (lstDirectExe.Count > 0)
                {
                    _coreConfig.route.rules.Add(new()
                    {
                        port = [53],
                        action = "hijack-dns",
                        process_path = lstDirectExe,
                    });

                    _coreConfig.route.rules.Add(new()
                    {
                        outbound = Global.DirectTag,
                        process_path = lstDirectExe,
                    });
                }

                // ICMP Routing
                var icmpRouting = _config.TunModeItem.IcmpRouting ?? "";
                if (!Global.TunIcmpRoutingPolicies.Contains(icmpRouting))
                {
                    icmpRouting = Global.TunIcmpRoutingPolicies.First();
                }
                if (icmpRouting == "direct")
                {
                    _coreConfig.route.rules.Add(new()
                    {
                        network = ["icmp"],
                        outbound = Global.DirectTag,
                    });
                }
                else if (icmpRouting != "rule")
                {
                    var rejectMethod = icmpRouting switch
                    {
                        "unreachable" => "default",
                        "drop" => "drop",
                        _ => "reply",
                    };
                    _coreConfig.route.rules.Add(new()
                    {
                        network = ["icmp"],
                        action = "reject",
                        method = rejectMethod,
                    });
                }
            }

            var routingItem = context.RoutingItem;
            var routingRules = JsonUtils.Deserialize<List<RulesItem>>(routingItem?.RuleSet) ?? [];
            routingRules = routingRules.Where(it => it.Enabled && it.RuleType != ERuleType.DNS).ToList();

            var disableDnsHijack = string.Equals(_config.TunModeItem.DnsMode, "disabled", StringComparison.OrdinalIgnoreCase);
            var enableBridge = context.IsTunEnabled && _config.TunModeItem.EnableBridge;

            if (!disableDnsHijack)
            {
                _coreConfig.route.rules.Add(new()
                {
                    port = [53],
                    action = "hijack-dns",
                });
            }
            if (_config.CoreBasicItem.EnableFinalFragment)
            {
                _coreConfig.route.rules.Add(new()
                {
                    action = "route-options",
                    tls_fragment = new()
                    {
                        segment = true,
                        record = true,
                    },
                });
            }

            var hostsDomains = new List<string>();
            if (rawDNSItem is not { Enabled: true })
            {
                var userHostsMap = Utils.ParseHostsToDictionary(simpleDnsItem.Hosts);
                hostsDomains.AddRange(userHostsMap.Select(kvp => kvp.Key));
                if (simpleDnsItem.UseSystemHosts == true)
                {
                    var systemHostsMap = Utils.GetSystemHosts();
                    hostsDomains.AddRange(systemHostsMap.Select(kvp => kvp.Key));
                }
            }
            if (hostsDomains.Count > 0)
            {
                var hostsResolveRule = new Rule4Sbox
                {
                    action = "resolve",
                };
                var hostsCounter = 0;
                foreach (var host in hostsDomains)
                {
                    var domainRule = new Rule4Sbox();
                    if (!ParseV2Domain(host, domainRule))
                    {
                        continue;
                    }
                    if (domainRule.domain_keyword?.Count > 0 && !host.Contains(':'))
                    {
                        domainRule.domain = domainRule.domain_keyword;
                        domainRule.domain_keyword = null;
                    }
                    if (domainRule.domain?.Count > 0)
                    {
                        hostsResolveRule.domain ??= [];
                        hostsResolveRule.domain.AddRange(domainRule.domain);
                        hostsCounter++;
                    }
                    else if (domainRule.domain_keyword?.Count > 0)
                    {
                        hostsResolveRule.domain_keyword ??= [];
                        hostsResolveRule.domain_keyword.AddRange(domainRule.domain_keyword);
                        hostsCounter++;
                    }
                    else if (domainRule.domain_suffix?.Count > 0)
                    {
                        hostsResolveRule.domain_suffix ??= [];
                        hostsResolveRule.domain_suffix.AddRange(domainRule.domain_suffix);
                        hostsCounter++;
                    }
                    else if (domainRule.domain_regex?.Count > 0)
                    {
                        hostsResolveRule.domain_regex ??= [];
                        hostsResolveRule.domain_regex.AddRange(domainRule.domain_regex);
                        hostsCounter++;
                    }
                    else if (domainRule.geosite?.Count > 0)
                    {
                        hostsResolveRule.geosite ??= [];
                        hostsResolveRule.geosite.AddRange(domainRule.geosite);
                        hostsCounter++;
                    }
                }
                if (hostsCounter > 0)
                {
                    _coreConfig.route.rules.Add(hostsResolveRule);
                }
            }

            TryAddBridgeRule(new()
            {
                clash_mode = nameof(ERuleMode.Direct),
            });
            _coreConfig.route.rules.Add(new()
            {
                outbound = Global.DirectTag,
                clash_mode = nameof(ERuleMode.Direct),
            });
            _coreConfig.route.rules.Add(new()
            {
                outbound = Global.ProxyTag,
                clash_mode = nameof(ERuleMode.Global),
            });

            var domainStrategy = _config.RoutingBasicItem.DomainStrategy4Singbox.NullIfEmpty();
            if (routingItem != null && routingItem.DomainStrategy4Singbox.IsNotEmpty())
            {
                domainStrategy = routingItem.DomainStrategy4Singbox;
            }
            var resolveRule = new Rule4Sbox
            {
                action = "resolve",
                strategy = domainStrategy,
                route_only = true,
            };
            var routingStrategy = routingItem.DomainStrategy.NullIfEmpty() ?? _config.RoutingBasicItem.DomainStrategy;
            if (routingStrategy == Global.IPOnDemand)
            {
                _coreConfig.route.rules.Add(resolveRule);
            }

            var sniffingEnabled = _config.Inbound.First().SniffingEnabled;
            if (sniffingEnabled || enableBridge)
            {
                // Pre-match: protocol and domain may be incomplete or missing.
                var hasIncompleteRule = false;
                var incompleteRuleOutbound = string.Empty;

                foreach (var rule in routingRules)
                {
                    var mayBeIncomplete = rule.Protocol?.Count > 0 || rule.Domain?.Count > 0;
                    var outboundTag = GenRoutingUserRuleOutbound(rule.OutboundTag ?? Global.ProxyTag);
                    if (sniffingEnabled && hasIncompleteRule && mayBeIncomplete && incompleteRuleOutbound != outboundTag)
                    {
                        break;
                    }
                    var conditionRule = GenRoutingUserRule(rule, outboundTag);
                    if (enableBridge
                        && rule.OutboundTag == Global.DirectTag
                        && conditionRule != null
                        && _coreConfig.route.rules.LastOrDefault() == conditionRule)
                    {
                        _coreConfig.route.rules.RemoveAt(_coreConfig.route.rules.Count - 1);
                        TryAddBridgeRule(conditionRule);
                        _coreConfig.route.rules.Add(conditionRule);
                    }
                    if (mayBeIncomplete)
                    {
                        hasIncompleteRule = true;
                        incompleteRuleOutbound = outboundTag;
                    }
                }
            }

            if (sniffingEnabled)
            {
                _coreConfig.route.rules.Add(new()
                {
                    action = "sniff"
                });
                if (!disableDnsHijack)
                {
                    _coreConfig.route.rules.Add(new()
                    {
                        protocol = ["dns"],
                        action = "hijack-dns",
                    });
                }
            }

            var ipRules = new List<RulesItem>();
            foreach (var rule in routingRules)
            {
                GenRoutingUserRule(rule);

                if (rule.Ip?.Count > 0)
                {
                    ipRules.Add(rule);
                }
            }
            if (routingStrategy == Global.IPIfNonMatch)
            {
                _coreConfig.route.rules.Add(resolveRule);
                foreach (var item2 in ipRules)
                {
                    GenRoutingUserRule(item2);
                }
            }

            var finalOutboundTag = RoutingRuleUtils.GetFinalOutboundTag(routingItem);
            if (finalOutboundTag == Global.BlockTag)
            {
                // sing-box has no block outbound, an unconditional reject rule is the fallback.
                _coreConfig.route.rules.Add(new()
                {
                    action = "reject",
                });
            }
            else
            {
                _coreConfig.route.final = GenRoutingUserRuleOutbound(finalOutboundTag);
            }

            void TryAddBridgeRule(Rule4Sbox rule)
            {
                if (!enableBridge)
                {
                    return;
                }
                var conditionRule = JsonUtils.DeepCopy(rule);
                conditionRule.outbound = null;
                conditionRule.action = null;

                // only L3 inbound (TUN, WireGuard...) supports bridge forwarding
                // resolve for fakeip dest, and only affects fakeip dest
                var resolveFakeipRule = AddConditionRule(conditionRule, new()
                {
                    inbound = ["tun"],
                });
                resolveFakeipRule.action = "resolve";

                var bridgeRule = AddConditionRule(JsonUtils.DeepCopy(conditionRule), new()
                {
                    inbound = ["tun"],
                    preferred_by = [Global.SingboxBridgeTag],
                });
                bridgeRule.outbound = Global.SingboxBridgeTag;

                _coreConfig.route.rules.Add(resolveFakeipRule);
                _coreConfig.route.rules.Add(bridgeRule);
            }
        }
        catch (Exception ex)
        {
            Logging.SaveLog(_tag, ex);
        }
    }

    private static string ToSingleAddressPrefix(string address)
    {
        var addr = address.Split('/').First();
        return IPAddress.TryParse(addr, out var ip)
            ? $"{addr}/{(ip.AddressFamily == AddressFamily.InterNetworkV6 ? 128 : 32)}"
            : address;
    }

    private List<string> BuildRoutingDirectExe()
    {
        var directExeSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        var allCoreInfo = CoreInfoManager.Instance.GetCoreInfo();

        foreach (var coreConfig in allCoreInfo)
        {
            if (!context.ProtectCoreTypeList.Contains(coreConfig.CoreType))
            {
                continue;
            }
            if (coreConfig.CoreType == ECoreType.v2rayN)
            {
                continue;
            }
            if (coreConfig.CoreExes == null)
            {
                continue;
            }
            //foreach (var baseExeName in coreConfig.CoreExes)
            //{
            //    directExeSet.Add(Utils.GetExeName(baseExeName));
            //}
            var exePath = CoreInfoManager.Instance.GetCoreExecFile(coreConfig, out _);
            if (!exePath.IsNullOrEmpty())
            {
                directExeSet.Add(exePath);
            }
        }

        return directExeSet.ToList();
    }

    private Rule4Sbox? GenRoutingUserRule(RulesItem? item, string? outboundTag = null)
    {
        try
        {
            if (item == null)
            {
                return null;
            }
            outboundTag ??= GenRoutingUserRuleOutbound(item.OutboundTag ?? Global.ProxyTag);
            var rules = _coreConfig.route.rules;

            var baseRule = new Rule4Sbox();
            if (!item.Port.IsNullOrEmpty())
            {
                var portRanges = item.Port.Split(',').Where(it => it.Contains('-')).Select(it => it.Replace("-", ":")).ToList();
                var ports = item.Port.Split(',').Where(it => !it.Contains('-')).Select(it => it.ToInt()).ToList();

                baseRule.port_range = portRanges.Count > 0 ? portRanges : null;
                baseRule.port = ports.Count > 0 ? ports : null;
            }
            if (!item.Network.IsNullOrEmpty())
            {
                baseRule.network = Utils.String2List(item.Network);
            }
            baseRule.protocol = item.Protocol.NullIfEmpty();
            baseRule.inbound = item.InboundTag.NullIfEmpty();

            var conditions = new List<Rule4Sbox>();
            var domainRule = BuildDomainRule(item.Domain);
            if (domainRule != null)
            {
                conditions.Add(domainRule);
            }
            var ipRule = BuildIpRule(item.Ip);
            if (ipRule != null)
            {
                conditions.Add(ipRule);
            }
            var processRules = BuildProcessRules(item.Process);
            if (processRules.Count == 1)
            {
                conditions.Add(processRules[0]);
            }
            else if (processRules.Count > 1)
            {
                conditions.Add(new Rule4Sbox
                {
                    type = "logical",
                    mode = "or",
                    rules = processRules,
                });
            }

            var hasBaseCondition = baseRule.port != null
                || baseRule.port_range != null
                || baseRule.network != null
                || baseRule.protocol != null
                || baseRule.inbound != null;

            if (conditions.Count == 0 && !hasBaseCondition)
            {
                return baseRule;
            }

            if (hasBaseCondition)
            {
                conditions.Insert(0, baseRule);
            }

            var combinedRule = AddConditionRule([.. conditions]);
            ApplyOutbound(combinedRule, outboundTag);
            rules.Add(combinedRule);
            return combinedRule;
        }
        catch (Exception ex)
        {
            Logging.SaveLog(_tag, ex);
        }
        return null;
    }

    private static Rule4Sbox? BuildDomainRule(List<string>? domains)
    {
        if (domains is not { Count: > 0 })
        {
            return null;
        }
        var rule = new Rule4Sbox();
        var count = 0;
        foreach (var domain in domains)
        {
            if (ParseV2Domain(domain, rule))
            {
                count++;
            }
        }
        if (count > 0)
        {
            return rule;
        }
        return null;
    }

    private static Rule4Sbox? BuildIpRule(List<string>? ips)
    {
        if (ips is not { Count: > 0 })
        {
            return null;
        }

        var negativeIps = ips.Where(it => it.StartsWith('!')).ToList();
        var positiveRule = new Rule4Sbox();
        var positiveCount = 0;
        foreach (var ip in ips.Except(negativeIps))
        {
            if (ParseV2Address(ip, positiveRule))
            {
                positiveCount++;
            }
        }

        var negativeRule = new Rule4Sbox();
        var negativeCount = 0;
        foreach (var it in negativeIps)
        {
            // Remove first '!' and trim spaces
            var ip = it[1..].Trim();
            if (ParseV2Address(ip, negativeRule))
            {
                negativeCount++;
            }
        }

        if (positiveCount == 0 && negativeCount == 0)
        {
            return null;
        }
        if (negativeCount == 0)
        {
            return positiveRule;
        }

        negativeRule.invert = true;
        if (positiveCount == 0)
        {
            return negativeRule;
        }

        return new Rule4Sbox
        {
            type = "logical",
            mode = "or",
            rules = [positiveRule, negativeRule],
        };
    }

    private static List<Rule4Sbox> BuildProcessRules(List<string>? processes)
    {
        var result = new List<Rule4Sbox>();
        if (processes is not { Count: > 0 })
        {
            return result;
        }
        var nameRule = new Rule4Sbox();
        var pathRule = new Rule4Sbox();
        foreach (var process in processes)
        {
            // sing-box doesn't support this, fall back to process name match
            if (process is "self/" or "xray/")
            {
                (nameRule.process_name ??= []).Add(Utils.GetExeName("sing-box"));
                continue;
            }

            if (process.Contains('/') || process.Contains('\\'))
            {
                var procPath = process;
                if (Utils.IsWindows())
                {
                    procPath = procPath.Replace('/', '\\');
                }
                (pathRule.process_path ??= []).Add(procPath);
                continue;
            }

            // sing-box strictly matches the exe suffix on Windows
            (nameRule.process_name ??= []).Add(Utils.GetExeName(process));
        }

        if (nameRule.process_name?.Count > 0)
        {
            result.Add(nameRule);
        }
        if (pathRule.process_path?.Count > 0)
        {
            result.Add(pathRule);
        }
        return result;
    }

    /// <summary>
    /// Combines multiple sing-box condition rules with AND semantics.
    /// Flattens into a single default rule when all inputs are non-logical, non-inverted,
    /// and have no conflicting fields; otherwise wraps them in a logical "and" rule.
    /// </summary>
    public static Rule4Sbox AddConditionRule(params Rule4Sbox?[] rules)
    {
        var expanded = new List<Rule4Sbox>();
        foreach (var rule in rules)
        {
            if (rule == null)
            {
                continue;
            }
            if (rule is { type: "logical", mode: "and", invert: not true, rules.Count: > 0 })
            {
                expanded.AddRange(rule.rules);
            }
            else
            {
                expanded.Add(rule);
            }
        }

        if (expanded.Count == 0)
        {
            return new Rule4Sbox();
        }
        if (expanded.Count == 1)
        {
            return expanded[0];
        }

        if (TryMergeFlatRules(expanded, out var merged))
        {
            return merged;
        }

        return new Rule4Sbox
        {
            type = "logical",
            mode = "and",
            rules = expanded,
        };
    }

    private static bool TryMergeFlatRules(List<Rule4Sbox> rules, out Rule4Sbox merged)
    {
        merged = new Rule4Sbox();
        foreach (var rule in rules)
        {
            if (rule.type == "logical" || rule.invert == true)
            {
                return false;
            }
            if (!TryMergeFlatCondition(merged, rule))
            {
                return false;
            }
        }
        return true;
    }

    private static bool HasDomainCondition(Rule4Sbox rule)
    {
        return rule.geosite != null
            || rule.domain != null
            || rule.domain_suffix != null
            || rule.domain_keyword != null
            || rule.domain_regex != null;
    }

    private static bool HasIpCondition(Rule4Sbox rule)
    {
        return rule.geoip != null
            || rule.ip_cidr != null
            || rule.ip_is_private != null;
    }

    private static bool TryMergeFlatCondition(Rule4Sbox target, Rule4Sbox source)
    {
        // sing-box ORs domain and IP within a single default rule, so combining them needs a logical rule.
        if ((HasDomainCondition(target) && HasIpCondition(source))
            || (HasIpCondition(target) && HasDomainCondition(source)))
        {
            return false;
        }

        static bool TryMergeValue<T>(T? targetValue, T? sourceValue, out T? mergedValue) where T : struct
        {
            mergedValue = targetValue;
            if (!sourceValue.HasValue)
            {
                return true;
            }
            if (targetValue.HasValue)
            {
                return false;
            }
            mergedValue = sourceValue;
            return true;
        }

        static bool TryMergeRef<T>(T? targetValue, T? sourceValue, out T? mergedValue) where T : class
        {
            mergedValue = targetValue;
            if (sourceValue == null)
            {
                return true;
            }
            if (targetValue != null)
            {
                return false;
            }
            mergedValue = sourceValue;
            return true;
        }

        if (!TryMergeRef(target.clash_mode, source.clash_mode, out var clashMode)) return false;
        target.clash_mode = clashMode;
        if (!TryMergeRef(target.inbound, source.inbound, out var inbound)) return false;
        target.inbound = inbound;
        if (!TryMergeRef(target.protocol, source.protocol, out var protocol)) return false;
        target.protocol = protocol;
        if (!TryMergeRef(target.network, source.network, out var network)) return false;
        target.network = network;
        if (!TryMergeRef(target.port, source.port, out var port)) return false;
        target.port = port;
        if (!TryMergeRef(target.port_range, source.port_range, out var portRange)) return false;
        target.port_range = portRange;
        if (!TryMergeRef(target.geosite, source.geosite, out var geosite)) return false;
        target.geosite = geosite;
        if (!TryMergeRef(target.domain, source.domain, out var domain)) return false;
        target.domain = domain;
        if (!TryMergeRef(target.domain_suffix, source.domain_suffix, out var domainSuffix)) return false;
        target.domain_suffix = domainSuffix;
        if (!TryMergeRef(target.domain_keyword, source.domain_keyword, out var domainKeyword)) return false;
        target.domain_keyword = domainKeyword;
        if (!TryMergeRef(target.domain_regex, source.domain_regex, out var domainRegex)) return false;
        target.domain_regex = domainRegex;
        if (!TryMergeRef(target.geoip, source.geoip, out var geoip)) return false;
        target.geoip = geoip;
        if (!TryMergeRef(target.ip_cidr, source.ip_cidr, out var ipCidr)) return false;
        target.ip_cidr = ipCidr;
        if (!TryMergeValue(target.ip_is_private, source.ip_is_private, out var ipIsPrivate)) return false;
        target.ip_is_private = ipIsPrivate;
        if (!TryMergeRef(target.source_ip_cidr, source.source_ip_cidr, out var sourceIpCidr)) return false;
        target.source_ip_cidr = sourceIpCidr;
        if (!TryMergeValue(target.source_ip_is_private, source.source_ip_is_private, out var sourceIpIsPrivate)) return false;
        target.source_ip_is_private = sourceIpIsPrivate;
        if (!TryMergeValue(target.source_port, source.source_port, out var sourcePort)) return false;
        target.source_port = sourcePort;
        if (!TryMergeRef(target.source_port_range, source.source_port_range, out var sourcePortRange)) return false;
        target.source_port_range = sourcePortRange;
        if (!TryMergeRef(target.process_name, source.process_name, out var processName)) return false;
        target.process_name = processName;
        if (!TryMergeRef(target.process_path, source.process_path, out var processPath)) return false;
        target.process_path = processPath;
        if (!TryMergeRef(target.rule_set, source.rule_set, out var ruleSet)) return false;
        target.rule_set = ruleSet;
        if (!TryMergeRef(target.query_type, source.query_type, out var queryType)) return false;
        target.query_type = queryType;
        if (!TryMergeRef(target.preferred_by, source.preferred_by, out var preferredBy)) return false;
        target.preferred_by = preferredBy;
        if (!TryMergeRef(target.match_response, source.match_response, out var matchResponse)) return false;
        target.match_response = matchResponse;
        if (!TryMergeRef(target.network_type, source.network_type, out var networkType)) return false;
        target.network_type = networkType;
        if (!TryMergeValue(target.network_is_expensive, source.network_is_expensive, out var networkIsExpensive)) return false;
        target.network_is_expensive = networkIsExpensive;
        if (!TryMergeValue(target.network_is_constrained, source.network_is_constrained, out var networkIsConstrained)) return false;
        target.network_is_constrained = networkIsConstrained;
        if (!TryMergeRef(target.wifi_ssid, source.wifi_ssid, out var wifiSsid)) return false;
        target.wifi_ssid = wifiSsid;
        if (!TryMergeRef(target.wifi_bssid, source.wifi_bssid, out var wifiBssid)) return false;
        target.wifi_bssid = wifiBssid;
        if (!TryMergeValue(target.ip_accept_any, source.ip_accept_any, out var ipAcceptAny)) return false;
        target.ip_accept_any = ipAcceptAny;
        if (!TryMergeValue(target.rule_set_ip_cidr_match_source, source.rule_set_ip_cidr_match_source, out var ruleSetIpCidrMatchSource)) return false;
        target.rule_set_ip_cidr_match_source = ruleSetIpCidrMatchSource;
        if (!TryMergeValue(target.rule_set_ip_cidr_accept_empty, source.rule_set_ip_cidr_accept_empty, out var ruleSetIpCidrAcceptEmpty)) return false;
        target.rule_set_ip_cidr_accept_empty = ruleSetIpCidrAcceptEmpty;

        return true;
    }

    private static void ApplyOutbound(Rule4Sbox rule, string? outboundTag)
    {
        if (outboundTag == Global.BlockTag)
        {
            rule.action = "reject";
        }
        else
        {
            rule.outbound = outboundTag;
        }
    }

    private static bool ParseV2Domain(string domain, Rule4Sbox rule)
    {
        if (domain.StartsWith('#') || domain.StartsWith("ext:") || domain.StartsWith("ext-domain:"))
        {
            return false;
        }
        else if (domain.StartsWith(Global.GeoSitePrefix))
        {
            rule.geosite ??= [];
            rule.geosite?.Add(domain[Global.GeoSitePrefix.Length..]);
        }
        else if (domain.StartsWith("regexp:"))
        {
            rule.domain_regex ??= [];
            rule.domain_regex?.Add(domain.Replace(Global.RoutingRuleComma, ",").Substring(7));
        }
        else if (domain.StartsWith("domain:"))
        {
            rule.domain_suffix ??= [];
            rule.domain_suffix?.Add(domain.Substring(7));
        }
        else if (domain.StartsWith("full:"))
        {
            rule.domain ??= [];
            rule.domain?.Add(domain.Substring(5));
        }
        else if (domain.StartsWith("keyword:"))
        {
            rule.domain_keyword ??= [];
            rule.domain_keyword?.Add(domain.Substring(8));
        }
        else if (domain.StartsWith("dotless:"))
        {
            rule.domain_keyword ??= [];
            rule.domain_keyword?.Add(domain.Substring(8));
        }
        else
        {
            rule.domain_keyword ??= [];
            rule.domain_keyword?.Add(domain);
        }
        return true;
    }

    private static bool ParseV2Address(string address, Rule4Sbox rule)
    {
        if (address.StartsWith("ext:") || address.StartsWith("ext-ip:"))
        {
            return false;
        }
        else if (address.Equals($"{Global.GeoIPPrefix}private"))
        {
            rule.ip_is_private = true;
        }
        else if (address.StartsWith(Global.GeoIPPrefix))
        {
            rule.geoip ??= [];
            rule.geoip?.Add(address[Global.GeoIPPrefix.Length..]);
        }
        else
        {
            rule.ip_cidr ??= [];
            rule.ip_cidr?.Add(address);
        }
        return true;
    }

    private string GenRoutingUserRuleOutbound(string outboundTag)
    {
        if (Global.OutboundTags.Contains(outboundTag))
        {
            return outboundTag;
        }

        var node = context.AllProxiesMap.GetValueOrDefault($"remark:{outboundTag}");

        if (node == null
            || (!Global.SingboxSupportConfigType.Contains(node.ConfigType)
            && !node.ConfigType.IsGroupType()
            && node.ConfigType is not EConfigType.Outbound))
        {
            return Global.ProxyTag;
        }

        var tag = $"{node.IndexId}-{Global.ProxyTag}-{node.Remarks}";
        if (_coreConfig.outbounds.Any(o => o.tag.StartsWith(tag))
            || (_coreConfig.endpoints != null && _coreConfig.endpoints.Any(e => e.tag.StartsWith(tag))))
        {
            return tag;
        }

        var proxyOutbounds = new CoreConfigSingboxService(context with { Node = node, }).BuildAllProxyOutbounds(tag);
        FillRangeProxy(proxyOutbounds, _coreConfig, false);

        return tag;
    }

    private string? GetDefaultDomainResolverStrategy()
    {
        var rawDNSItem = context.RawDnsItem;
        if (rawDNSItem is { Enabled: true })
        {
            return rawDNSItem.DomainStrategy4Freedom.IsNullOrEmpty() ? null : rawDNSItem.DomainStrategy4Freedom;
        }

        return Utils.DomainStrategy4Sbox(context.SimpleDnsItem.Strategy4ProxyDial);
    }
}
