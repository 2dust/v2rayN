namespace ServiceLib.Services.CoreConfig;

/// <summary>Connects a custom profile's native resolver to the local SOCKS/TUN path.</summary>
internal static class CustomProfileDns
{
    // A profile may send its own upstream queries through the TUN. Only explicit
    // port-53 destinations need a process-scoped exception to client interception.
    internal static IEnumerable<IPAddress> GetUpstreamAddresses(JsonArray? servers)
    {
        foreach (var server in servers ?? [])
        {
            var value = server;
            if (server is JsonObject entry)
            {
                if (entry["type"]?.ToString() is not (null or "udp" or "tcp")
                    || (entry["server_port"] ?? entry["port"])?.ToString() is not (null or "0" or "53"))
                {
                    continue;
                }
                value = entry["server"] ?? entry["address"];
            }
            var (host, scheme, port, _) = Utils.ParseUrl(value?.ToString());
            if (scheme is ("" or "udp" or "tcp" or "udp+local" or "tcp+local") && port is 0 or 53
                && IPAddress.TryParse(host, out var address) && !IPAddress.IsLoopback(address))
            {
                yield return address;
            }
        }
    }

    private static bool HasSettings(JsonObject profile)
    {
        if (profile["dns"] is null)
        {
            return false;
        }
        if (profile["dns"] is not JsonObject dns || dns["servers"] is not (null or JsonArray))
        {
            throw new JsonException();
        }
        // Hosts, split DNS, query strategies and rules are meaningful even without servers.
        return dns.Any(p => p.Value is not (null or JsonArray { Count: 0 } or JsonObject { Count: 0 }));
    }

    internal static (bool Modified, bool ForwardDns) Prepare(CoreConfigContext context, JsonObject profile,
        JsonObject? socks, bool nativeTun)
    {
        if (HasSettings(profile))
        {
            if (socks != null)
            {
                return (RouteFromSocks(profile, context.RunCoreType, socks), true);
            }
            return (nativeTun && RouteFromTun(profile, context), false);
        }

        // Even with a separate TUN helper the main core may resolve domains itself,
        // for example when evaluating Xray IPOnDemand routing rules.
        if (profile["outbounds"] is not JsonArray { Count: > 0 }
            && !(context.RunCoreType == ECoreType.sing_box && profile["endpoints"] is JsonArray { Count: > 0 }))
        {
            return (false, false);
        }
        ApplyAppSettings(context, profile);
        if (nativeTun)
        {
            RouteFromTun(profile, context);
        }
        return (true, false);
    }

    private static void ApplyAppSettings(CoreConfigContext context, JsonObject profile)
    {
        if (context.RunCoreType == ECoreType.sing_box)
        {
            new CoreConfigSingboxService(context).ApplyDnsToProfile(profile);
        }
        else
        {
            new CoreConfigV2rayService(context).ApplyDnsToProfile(profile);
        }
    }

    // Full templates replace generated DNS and routing. A pre-SOCKS template must
    // still reach the selected profile, even when its own final route is DIRECT.
    internal static void ApplyTemplateDns(CoreConfigContext context, JsonObject template, JsonObject generated)
    {
        if (context.ForwardDnsToProfile)
        {
            template["dns"] = generated["dns"]!.DeepClone();
            if (context.RunCoreType == ECoreType.sing_box)
            {
                var route = template["route"] ??= new JsonObject();
                route["default_domain_resolver"] = Global.SingboxRemoteDNSTag;
            }
            else
            {
                var rules = GetRules(template, context.RunCoreType);
                rules.Insert(0, new JsonObject
                {
                    ["inboundTag"] = new JsonArray(Global.DnsTag),
                    ["outboundTag"] = Global.ProxyTag,
                });
            }
        }
        else if (!HasSettings(template))
        {
            ApplyAppSettings(context, template);
        }
        else
        {
            return;
        }
        if (context.IsTunEnabled && context.HasTunInbound(template))
        {
            RouteFromTun(template, context);
        }
    }

    // TCP works even on SOCKS listeners with UDP disabled. The destination is only a
    // marker inside SOCKS. Never dial the host's loopback resolver or open a DNS port.
    private static bool RouteFromSocks(JsonObject profile, ECoreType core, JsonObject socks)
    {
        var rules = GetRules(profile, core);
        if (core == ECoreType.Xray && HasXrayDnsRoute(profile, rules, socks["tag"]?.ToString()))
        {
            return false;
        }
        var rule = CreateRule(profile, core, socks);
        rule["network"] = "tcp";
        rule[core == ECoreType.sing_box ? "ip_cidr" : "ip"] = new JsonArray($"{Global.Loopback}/32");
        rules.Insert(0, rule);
        return true;
    }

    private static bool RouteFromTun(JsonObject profile, CoreConfigContext context)
    {
        var core = context.RunCoreType;
        var rules = GetRules(profile, core);
        var singBox = core == ECoreType.sing_box;
        var modified = false;
        foreach (var tun in profile["inbounds"]!.AsArray().OfType<JsonObject>()
                     .Where(i => context.InboundProtocol(i) == "tun"))
        {
            // Preserve explicit native policies, including split DNS. A rule for
            // another inbound cannot intercept traffic arriving on this adapter.
            if (tun["dns_mode"]?.ToString() == "disabled" || rules.OfType<JsonObject>().Any(rule =>
                MatchesInbound(rule[singBox ? "inbound" : "inboundTag"], tun["tag"]?.ToString())
                && (singBox ? rule["action"]?.ToString() == "hijack-dns"
                    : FindDnsOutbound(profile, rule["outboundTag"]?.ToString()) != null)))
            {
                continue;
            }
            rules.Insert(0, CreateRule(profile, core, tun));
            modified = true;
        }
        return modified;
    }

    private static bool MatchesInbound(JsonNode? filter, string? tag) => filter switch
    {
        null or JsonArray { Count: 0 } => true,
        JsonArray tags => tags.Any(t => t?.ToString() == tag),
        _ => filter.ToString() == tag,
    };

    private static JsonArray GetRules(JsonObject profile, ECoreType core)
    {
        var route = profile[core == ECoreType.sing_box ? "route" : "routing"] ??= new JsonObject();
        return (route["rules"] ??= new JsonArray()).AsArray();
    }

    internal static bool IsXrayDnsOutbound(JsonObject outbound) =>
        string.Equals(outbound["protocol"]?.ToString(), "dns", StringComparison.OrdinalIgnoreCase);

    private static JsonObject? FindDnsOutbound(JsonObject profile, string? tag) =>
        tag.IsNotEmpty() && profile["outbounds"] is JsonArray outbounds
            ? outbounds.OfType<JsonObject>().FirstOrDefault(o => IsXrayDnsOutbound(o) && o["tag"]?.ToString() == tag)
            : null;

    // "direct" without a rewrite forwards the original client address. The SOCKS
    // marker has no such address, so it must never be passed to that dialer.
    private static bool CanHandleMarker(JsonObject outbound)
    {
        if (outbound["settings"] is not JsonObject settings || settings["rewriteAddress"] != null || settings["address"] != null)
        {
            return true;
        }
        return settings["nonIPQuery"]?.ToString() != "skip" && !(settings["rules"] is JsonArray actions
            && actions.OfType<JsonObject>().Any(a => a["action"]?.ToString().Equals("direct", StringComparison.OrdinalIgnoreCase) == true));
    }

    // Reuse a guaranteed first match without rewriting the profile. For other rule
    // shapes the scoped route above still sends the request to the profile's resolver.
    private static bool HasXrayDnsRoute(JsonObject profile, JsonArray rules, string? inbound)
    {
        foreach (var rule in rules.OfType<JsonObject>())
        {
            if (!MatchesInbound(rule["inboundTag"], inbound))
            {
                continue;
            }
            return rule["port"]?.ToString() == "53"
                && rule["network"]?.ToString() is null or "tcp" or "tcp,udp" or "udp,tcp"
                && rule["inboundTag"] is null or JsonArray
                && rule.All(p => p.Key is "type" or "ruleTag" or "inboundTag" or "port" or "network" or "outboundTag")
                && FindDnsOutbound(profile, rule["outboundTag"]?.ToString()) is { } dns && CanHandleMarker(dns);
        }
        return false;
    }

    private static JsonObject CreateRule(JsonObject profile, ECoreType core, JsonObject inbound)
    {
        var tag = EnsureTag(inbound, profile["inbounds"]!.AsArray(), "v2rayn-dns-in");
        if (core == ECoreType.sing_box)
        {
            return new JsonObject { ["inbound"] = tag, ["port"] = 53, ["action"] = "hijack-dns" };
        }

        var outbounds = (profile["outbounds"] ??= new JsonArray()).AsArray();
        var dns = outbounds.OfType<JsonObject>().FirstOrDefault(IsXrayDnsOutbound);
        if (dns == null)
        {
            dns = new JsonObject { ["protocol"] = "dns" };
            outbounds.Add(dns);
        }
        else if (!string.Equals(inbound["protocol"]?.ToString(), "tun", StringComparison.OrdinalIgnoreCase) && !CanHandleMarker(dns))
        {
            // Preserve the original outbound for real destinations. For the marker
            // keep all qType/domain filters, refusing only unaddressed passthrough.
            dns = dns.DeepClone().AsObject();
            dns.Remove("tag");
            var settings = dns["settings"]!.AsObject();
            if (settings["nonIPQuery"] != null)
            {
                settings["nonIPQuery"] = "reject";
            }
            if (settings["rules"] is JsonArray actions)
            {
                foreach (var action in actions.OfType<JsonObject>().Where(a => a["action"]?.ToString().Equals("direct", StringComparison.OrdinalIgnoreCase) == true))
                {
                    action["action"] = "return";
                    action["rCode"] = 5;
                }
            }
            outbounds.Add(dns);
        }
        return new JsonObject
        {
            ["type"] = "field",
            ["inboundTag"] = new JsonArray(tag),
            ["port"] = "53",
            ["outboundTag"] = EnsureTag(dns, outbounds, "v2rayn-dns-out"),
        };
    }

    internal static string EnsureTag(JsonObject item, JsonArray items, string prefix)
    {
        var tag = item["tag"]?.ToString();
        if (tag.IsNotEmpty())
        {
            return tag;
        }
        tag = UniqueTag(items, prefix);
        item["tag"] = tag;
        return tag;
    }

    internal static string UniqueTag(JsonArray items, string prefix)
    {
        var tag = prefix;
        for (var i = 1; items.OfType<JsonObject>().Any(o => o["tag"]?.ToString() == tag); i++)
        {
            tag = $"{prefix}-{i}";
        }
        return tag;
    }
}
