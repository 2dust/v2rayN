namespace GoodPing;

/// <summary>The configs of the two cores. They go to the cores through stdin, never to a file.</summary>
public static class CoreConfig
{
    // Echo of the Xray in xray-whisper goes around an adapter with this name.
    public const string TunName = "singbox_tun";

    /// <summary>The server's own outbounds and routing, behind one local port for SOCKS and HTTP.</summary>
    /// <param name="onlyServer">Without the routing, so that everything goes through the server.</param>
    public static string Xray(Server server, int port, bool onlyServer = false)
    {
        var config = new JsonObject
        {
            ["log"] = new JsonObject { ["loglevel"] = "none", ["access"] = "none" },
            ["inbounds"] = new JsonArray(new JsonObject
            {
                ["tag"] = "socks",
                ["listen"] = "127.0.0.1",
                ["port"] = port,
                ["protocol"] = "socks",
                ["settings"] = new JsonObject { ["auth"] = "noauth", ["udp"] = true },
            }),
        };
        foreach (var part in onlyServer ? new[] { "outbounds" } : ["outbounds", "routing", "dns"])
        {
            if (server.Config[part] is { } value)
            {
                config[part] = value.DeepClone();
            }
        }
        return config.ToJsonString();
    }

    /// <summary>The names of the servers, which have to be looked up outside the tunnel.</summary>
    public static string[] Domains(Server server)
    {
        var found = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        void Look(JsonNode? node)
        {
            switch (node)
            {
                case JsonArray list:
                    foreach (var item in list)
                    {
                        Look(item);
                    }
                    break;

                case JsonObject item:
                    foreach (var (name, value) in item)
                    {
                        if (name == "address" && value is JsonValue text && text.TryGetValue<string>(out var address)
                            && Uri.CheckHostName(address) == UriHostNameType.Dns)
                        {
                            found.Add(address);
                        }
                        Look(value);
                    }
                    break;
            }
        }
        foreach (var outbound in server.Config["outbounds"]!.AsArray())
        {
            Look(outbound?["settings"]);
        }
        return found.ToArray();
    }

    /// <summary>A network adapter that takes all the traffic of Windows to the local port of Xray.</summary>
    public static string SingBox(int port, string xrayPath, string[] domains, bool ipv6)
    {
        static JsonArray List(params string[] items)
        {
            return new JsonArray(items.Select(t => (JsonNode?)t).ToArray());
        }

        var dnsRules = new JsonArray();
        if (domains.Length > 0)
        {
            dnsRules.Add(new JsonObject { ["domain"] = List(domains), ["server"] = "direct" });
        }
        return new JsonObject
        {
            ["log"] = new JsonObject { ["disabled"] = true },
            ["dns"] = new JsonObject
            {
                ["servers"] = new JsonArray(
                    new JsonObject { ["tag"] = "remote", ["type"] = "https", ["server"] = "1.1.1.1", ["detour"] = "proxy" },
                    new JsonObject { ["tag"] = "direct", ["type"] = "local" }),
                ["rules"] = dnsRules,
                ["final"] = "remote",
                ["strategy"] = "ipv4_only",
            },
            ["inbounds"] = new JsonArray(new JsonObject
            {
                ["type"] = "tun",
                ["tag"] = "tun",
                ["interface_name"] = TunName,
                ["address"] = ipv6 ? List("172.18.0.1/30", "fdfe:dcba:9876::1/126") : List("172.18.0.1/30"),
                ["mtu"] = 9000,
                ["auto_route"] = true,
                ["strict_route"] = false,
            }),
            ["outbounds"] = new JsonArray(
                new JsonObject { ["type"] = "socks", ["tag"] = "proxy", ["server"] = "127.0.0.1", ["server_port"] = port, ["version"] = "5" },
                new JsonObject { ["type"] = "direct", ["tag"] = "direct" }),
            ["route"] = new JsonObject
            {
                ["auto_detect_interface"] = true,
                ["default_domain_resolver"] = "direct",
                ["final"] = "proxy",
                ["rules"] = new JsonArray(
                    new JsonObject { ["process_path"] = List(xrayPath), ["outbound"] = "direct" },
                    new JsonObject { ["port"] = new JsonArray(53), ["action"] = "hijack-dns" },
                    new JsonObject { ["network"] = List("udp"), ["port"] = new JsonArray(135, 137, 138, 139, 5353), ["action"] = "reject" },
                    new JsonObject { ["ip_cidr"] = List("224.0.0.0/3", "ff00::/8"), ["action"] = "reject" },
                    new JsonObject { ["ip_cidr"] = List("172.18.0.1/32"), ["action"] = "reject", ["method"] = "drop" },
                    new JsonObject { ["network"] = List("icmp"), ["action"] = "reject", ["method"] = "reply" },
                    new JsonObject { ["ip_is_private"] = true, ["outbound"] = "direct" },
                    new JsonObject { ["ip_version"] = 6, ["action"] = "reject" }),
            },
        }.ToJsonString();
    }
}
