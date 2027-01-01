namespace ServiceLib.Common;

public static class DnsSettingsUtils
{
    public static bool IsValidSimple(SimpleDNSItem item)
    {
        if (item.FakeIP == true)
        {
            if (item.FakeIPRange.IsNotEmpty() && (!IPNetwork.TryParse(item.FakeIPRange.Trim(), out var range)
                || range.BaseAddress.AddressFamily != AddressFamily.InterNetwork || range.PrefixLength == 32))
            {
                return false;
            }
            if (item.BlockAAAAQuery != true && item.FakeIPv6 == true
                && !FakeIPUtils.TryParseIPv6Range(item.FakeIPv6Range, out _, out _))
            {
                return false;
            }
        }

        return ParseRemoteServers(item.RemoteDNS) != null
            && IsValidList(item.DirectDNS) && IsValidList(item.BootstrapDNS);
    }

    internal static List<string>? ParseRemoteServers(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return [Global.DomainRemoteDNSAddress.First()];
        }

        var servers = text.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        // Upgrade only the former built-in IP presets, without modifying saved settings.
        for (var i = 0; i < servers.Length; i++)
        {
            servers[i] = servers[i] switch
            {
                "8.8.8.8" => "https://dns.google/dns-query",
                "1.1.1.1" => "https://cloudflare-dns.com/dns-query",
                "185.222.222.222" => "https://doh.dns.sb/dns-query",
                "208.67.222.222" => "https://doh.opendns.com/dns-query",
                "77.88.8.8" => "https://common.dot.dns.yandex.net/dns-query",
                _ => servers[i],
            };
        }
        // A +local scheme or a Mihomo fragment could bypass the selected proxy.
        if (servers.Length == 0 || servers.Any(address => !address.StartsWith("https://", StringComparison.Ordinal)
            || !Uri.TryCreate(address, UriKind.Absolute, out var uri) || !uri.IsWellFormedOriginalString()
            || uri.UserInfo.Length != 0 || uri.Fragment.Length != 0 || uri.Port == 0))
        {
            return null;
        }
        return servers.Distinct().ToList();
    }

    private static bool IsValidList(string? text)
    {
        if (text.IsNullOrEmpty())
        {
            return true;
        }

        var addresses = text.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        return addresses.Length > 0 && addresses.All(address => IsValidServer(address, null));
    }

    public static bool IsValidDomainDns(ECoreType core, string? address) =>
        address.IsNullOrEmpty() || IsValidServer(address, core);

    // Unknown URL schemes can initialize a classic UDP client in Xray, even when
    // its configuration check succeeds. Check the transport before handing it off.
    internal static bool IsValidServer(string address, ECoreType? core)
    {
        if (IPAddress.TryParse(address, out _))
        {
            return true;
        }
        var url = address.Contains("://") ? address : $"udp://{address}";
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)
            || uri.Host.IsNullOrEmpty() || uri.UserInfo.Length != 0 || uri.Port == 0)
        {
            return false;
        }
        return uri.Scheme switch
        {
            "udp" or "tcp" or "https" or "udp+local" or "tcp+local" or "https+local" => true,
            "h2c" or "h2c+local" => core != ECoreType.sing_box,
            "dhcp" => core != ECoreType.Xray,
            _ => false,
        };
    }

    // A saved resolver from an older core must not prevent disabling that profile.
    public static bool IsValidProfile(ECoreType core, bool enabled, string? domainDns, string? normalDns, string? tunDns) =>
        !enabled || (IsValidDomainDns(core, domainDns) && IsValidCustom(core, normalDns) && IsValidCustom(core, tunDns));

    public static bool IsValidCustom(ECoreType core, string? content) =>
        content.IsNullOrEmpty() || ParseCustom(core, content) != null;

    // Keep the original JSON tree. Deserializing through the generated config models
    // loses provider options and rejects valid scalar forms of sing-box rule fields.
    internal static JsonObject? ParseCustom(ECoreType core, string content)
    {
        if (core == ECoreType.Xray && !content.Contains('{') && !content.Contains('}'))
        {
            var addresses = content.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
            return addresses.Length > 0 && addresses.All(a => IsValidServer(a, core))
                ? new JsonObject { ["servers"] = new JsonArray(addresses.Select(a => (JsonNode)a).ToArray()) }
                : null;
        }

        var dns = ParseObject(content);
        if (dns?["servers"] is not JsonArray { Count: > 0 } servers)
        {
            return null;
        }
        return core switch
        {
            ECoreType.Xray when servers.All(s => IsXrayServer(s is JsonObject ? s["address"] : s)) => dns,
            ECoreType.sing_box when servers.All(s => s is JsonObject && IsSingboxServer(s["type"]))
                && (dns["rules"] is null || dns["rules"] is JsonArray rules && rules.All(r => r is JsonObject)) => dns,
            _ => null,
        };

        static bool IsSingboxServer(JsonNode? node) =>
            node is JsonValue value && value.TryGetValue<string>(out var text) && !string.IsNullOrWhiteSpace(text);

        static bool IsXrayServer(JsonNode? node) =>
            node is JsonValue value && value.TryGetValue<string>(out var text) && IsValidServer(text, ECoreType.Xray);
    }

    private static JsonObject? ParseObject(string? content)
    {
        if (content.IsNullOrEmpty())
        {
            return null;
        }
        try
        {
            var options = new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowDuplicateProperties = false };
            return JsonNode.Parse(content, documentOptions: options) as JsonObject;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    // Both the updater and the generator need to recognize scalar and list forms,
    // including rule sets inside logical rules. Only modify a parsed runtime copy.
    internal static IEnumerable<string> GetRuleSets(JsonArray? rules)
    {
        if (rules == null)
        {
            yield break;
        }
        foreach (var rule in rules.OfType<JsonObject>())
        {
            foreach (var name in GetRuleSets(rule["rules"] as JsonArray))
            {
                yield return name;
            }
            var sets = ReadTags("rule_set").ToList();
            if (rule.ContainsKey("geosite") || rule.ContainsKey("geoip"))
            {
                sets.AddRange(ReadTags("geosite").Select(tag => $"geosite-{tag}"));
                sets.AddRange(ReadTags("geoip").Select(tag => $"geoip-{tag}"));
                rule.Remove("geosite");
                rule.Remove("geoip");
                rule["rule_set"] = JsonUtils.SerializeToNode(sets);
            }
            foreach (var name in sets)
            {
                yield return name;
            }

            IEnumerable<string> ReadTags(string key) => rule[key] switch
            {
                JsonArray list => list.OfType<JsonValue>().Select(v => v.ToString()),
                JsonValue value => [value.ToString()],
                _ => [],
            };
        }
    }

    public static void CollectRuleSets(string? content, ICollection<string> geoip, ICollection<string> geosite)
    {
        if (ParseObject(content)?["rules"] is not JsonArray rules)
        {
            return;
        }

        foreach (var name in GetRuleSets(rules))
        {
            if (name.StartsWith("geoip-", StringComparison.Ordinal))
            {
                geoip.Add(name["geoip-".Length..]);
            }
            else if (name.StartsWith("geosite-", StringComparison.Ordinal))
            {
                geosite.Add(name["geosite-".Length..]);
            }
        }
    }
}
