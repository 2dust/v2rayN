using YamlDotNet.RepresentationModel;

namespace ServiceLib.Services.CoreConfig;

/// <summary>
/// Core configuration file processing class.
/// The TUN state is taken as a snapshot so the generated config always agrees
/// with the launch elevation decision (see CoreManager.ShouldRunAsSudo).
/// </summary>
public class CoreConfigClashService(Config config, bool isTunEnabled)
{
    private static readonly string _tag = "CoreConfigClashService";

    internal static string GetProfilePath(string address) =>
        File.Exists(address) ? address : Utils.GetConfigPath(address);

    private const string StringTag = "__strn__";

    private static YamlMappingNode ParseProfile(string text)
    {
        text = text.Replace("!<str>", StringTag);
        if (text.Contains("<<:") && text.Contains('*') && text.Contains('&'))
        {
            text = YamlUtils.PreprocessYaml(text) ?? "";
        }
        return YamlUtils.FromYaml(text);
    }

    // A Mihomo rule pointing to a DNS outbound would be bypassed in Global and
    // Direct modes. Use the core's own TCP resolver independently of its rules.
    internal static IPEndPoint? GetProfileDnsListener(string text, out bool disabled)
    {
        disabled = false;
        var profile = ParseProfile(text);
        if (!profile.Children.TryGetValue("dns", out var section)
            || section is not YamlMappingNode { Children.Count: > 0 } dns)
        {
            return null;
        }
        if (dns.Children.TryGetValue("enable", out var enabled)
            && bool.TryParse(enabled.ToString(), out var active) && !active)
        {
            disabled = true;
            return null;
        }

        if (dns.Children.TryGetValue("listen", out var value) && value.ToString().IsNotEmpty())
        {
            var listen = value.ToString();
            if (listen.StartsWith(':') || listen.StartsWith("localhost:", StringComparison.OrdinalIgnoreCase))
            {
                listen = Global.Loopback + listen[listen.IndexOf(':')..];
            }
            if (!IPEndPoint.TryParse(listen, out var endpoint) || endpoint.Port == 0)
            {
                throw new FormatException("dns.listen");
            }
            if (endpoint.Address.Equals(IPAddress.Any))
            {
                return new(IPAddress.Loopback, endpoint.Port);
            }
            if (endpoint.Address.Equals(IPAddress.IPv6Any))
            {
                return new(IPAddress.IPv6Loopback, endpoint.Port);
            }
            // Never turn an arbitrary profile value into a direct DNS destination.
            return IPAddress.IsLoopback(endpoint.Address) ? endpoint : throw new FormatException("dns.listen");
        }

        // Mihomo binds both transports on the same port.
        for (var attempt = 0; ; attempt++)
        {
            using var tcp = new TcpListener(IPAddress.Loopback, 0);
            tcp.Start();
            var local = (IPEndPoint)tcp.LocalEndpoint;
            try
            {
                using var udp = new UdpClient(local);
                return local;
            }
            catch (SocketException ex) when (ex.SocketErrorCode == SocketError.AddressAlreadyInUse && attempt < 4)
            {
                // Pick a different ephemeral port.
            }
        }
    }

    // Apply after the full template so that the helper cannot replace the profile's resolver.
    internal static void ApplyHelperDns(CoreConfigContext context, JsonObject config)
    {
        var singBox = context.RunCoreType == ECoreType.sing_box;
        var route = config[singBox ? "route" : "routing"] ??= new JsonObject();
        var rules = (route["rules"] ??= new JsonArray()).AsArray();
        if (context.MihomoDnsListener is { } listener)
        {
            if (singBox)
            {
                config["dns"] = new JsonObject
                {
                    ["servers"] = new JsonArray(new JsonObject
                    {
                        ["tag"] = Global.SingboxRemoteDNSTag,
                        ["type"] = "tcp",
                        ["server"] = listener.Address.ToString(),
                        ["server_port"] = listener.Port,
                    }),
                    ["final"] = Global.SingboxRemoteDNSTag,
                    ["disable_cache"] = true,
                };
                route["default_domain_resolver"] = new JsonObject { ["server"] = Global.SingboxRemoteDNSTag };
                // A full template replaces the port-53 rule built by sing-box generation.
                if (context.FullConfigTemplate is { Enabled: true })
                {
                    rules.Insert(0, new JsonObject { ["port"] = 53, ["action"] = "hijack-dns" });
                }
            }
            else
            {
                config["dns"] = new JsonObject
                {
                    ["servers"] = new JsonArray($"tcp+local://{listener}"),
                    ["tag"] = Global.DnsTag,
                    ["disableCache"] = true,
                    ["useSystemHosts"] = false,
                };
                rules.Insert(0, new JsonObject
                {
                    ["inboundTag"] = new JsonArray(Global.DnsTag),
                    ["outboundTag"] = Global.ProxyTag,
                });

                // Xray's built-in resolver handles its own lookups. DNS packets sent by
                // SOCKS clients also need to reach the profile, over their original transport.
                var outbounds = (config["outbounds"] ??= new JsonArray()).AsArray();
                const string prefix = "v2rayn-mihomo-dns";
                var tag = prefix;
                for (var i = 1; outbounds.OfType<JsonObject>().Any(o => o["tag"]?.ToString() == tag); i++)
                {
                    tag = $"{prefix}-{i}";
                }
                outbounds.Add(new JsonObject
                {
                    ["protocol"] = "freedom",
                    ["tag"] = tag,
                    ["settings"] = new JsonObject { ["redirect"] = listener.ToString() },
                });
                rules.Insert(0, new JsonObject { ["type"] = "field", ["port"] = "53", ["outboundTag"] = tag });
            }
            return;
        }

        // DNS was explicitly disabled. Forward the original request through SOCKS.
        config.Remove("dns");
        if (singBox)
        {
            route.AsObject().Remove("default_domain_resolver");
            for (var i = rules.Count - 1; i >= 0; i--)
            {
                if (rules[i]?["action"]?.ToString() is "hijack-dns" or "resolve")
                {
                    rules.RemoveAt(i);
                }
            }
            rules.Insert(0, new JsonObject { ["port"] = 53, ["outbound"] = Global.ProxyTag });
        }
        else
        {
            route["domainStrategy"] = Global.AsIs;
            rules.Insert(0, new JsonObject { ["type"] = "field", ["port"] = "53", ["outboundTag"] = Global.ProxyTag });
        }
    }

    public async Task<RetResult> GenerateClientCustomConfig(
        ProfileItem node, string? fileName, string? profile = null, IPEndPoint? dnsListener = null)
    {
        var ret = new RetResult();
        if (node == null || fileName is null)
        {
            ret.Msg = ResUI.CheckServerSettings;
            return ret;
        }

        ret.Msg = ResUI.InitialConfiguration;

        try
        {
            var text = profile ?? await File.ReadAllTextAsync(GetProfilePath(node.Address));
            var fileContent = ParseProfile(text);
            if (fileContent.Children.Count == 0)
            {
                ret.Msg = ResUI.FailedConversionConfiguration;
                return ret;
            }

            //mixed-port
            //fileContent["mixed-port"] = ConfigTextHandler.GetLocalPort();
            fileContent.Children[new YamlScalarNode("mixed-port")] = new YamlScalarNode(ConfigTextHandler.GetLocalPort().ToString());
            //log-level
            //fileContent["log-level"] = GetLogLevel(config.CoreBasicItem.Loglevel);
            fileContent.Children[new YamlScalarNode("log-level")] = new YamlScalarNode(GetLogLevel(config.CoreBasicItem.Loglevel));

            //external-controller
            //fileContent["external-controller"] = $"{Global.Loopback}:{AppManager.Instance.StatePort2}";
            fileContent.Children[new YamlScalarNode("external-controller")] = new YamlScalarNode($"{Global.Loopback}:{AppManager.Instance.StatePort2}");
            //fileContent.Remove("secret");
            fileContent.Children.Remove(new YamlScalarNode("secret"));
            //allow-lan
            if (config.Inbound.First().AllowLANConn)
            {
                //fileContent["allow-lan"] = "true";
                fileContent.Children[new YamlScalarNode("allow-lan")] = new YamlScalarNode("true");
                //fileContent["bind-address"] = "*";
                fileContent.Children[new YamlScalarNode("bind-address")] = new YamlScalarNode("*");
            }
            else
            {
                //fileContent["allow-lan"] = "false";
                fileContent.Children[new YamlScalarNode("allow-lan")] = new YamlScalarNode("false");
            }

            // Mihomo suppresses AAAA answers when its global IPv6 switch is off.
            // Keep an explicit profile choice even when the app has a different default.
            if (fileContent.Children.TryGetValue("dns", out var dnsNode) && dnsNode is YamlMappingNode dns
                && dns.Children.TryGetValue("ipv6", out var dnsIPv6))
            {
                fileContent.Children.TryAdd("ipv6", dnsIPv6);
            }
            else
            {
                fileContent.Children.TryAdd("ipv6", new YamlScalarNode(config.ClashUIItem.EnableIPv6 ? "true" : "false"));
            }

            fileContent.Children.TryAdd(new YamlScalarNode("mode"), new YamlScalarNode(nameof(ERuleMode.Rule)));

            //enable tun mode
            if (isTunEnabled)
            {
                var tun = EmbedUtils.GetEmbedText(Global.ClashTunYaml);
                if (tun.IsNotEmpty())
                {
                    var tunContent = YamlUtils.FromYaml(tun);
                    if (tunContent != null)
                    {
                        //fileContent["tun"] = tunContent["tun"];
                        fileContent.Children[new YamlScalarNode("tun")] = tunContent.Children[new YamlScalarNode("tun")];
                    }
                }
            }

            // A profile may explicitly disable DNS or supply its own split DNS policy.
            // In either case it takes precedence over the app's Mihomo mixin.
            try
            {
                await MixinContent(fileContent);
            }
            catch (Exception ex)
            {
                Logging.SaveLog($"{_tag}-Mixin", ex);
            }

            if (fileContent.Children.TryGetValue("dns", out var profileDns)
                && profileDns is YamlMappingNode { Children.Count: > 0 } mapping)
            {
                if (isTunEnabled || dnsListener != null)
                {
                    mapping.Children.TryAdd("enable", new YamlScalarNode("true"));
                }
                if (dnsListener is { } listener
                    && (!mapping.Children.TryGetValue("listen", out var address) || address.ToString().IsNullOrEmpty()))
                {
                    mapping.Children["listen"] = new YamlScalarNode(listener.ToString());
                }
            }

            if (isTunEnabled)
            {
                if (!fileContent.Children.TryGetValue("tun", out var tunNode)
                    || tunNode is not YamlMappingNode tunMap || !tunMap.Children.TryGetValue("enable", out var enabled)
                    || !bool.TryParse(enabled.ToString(), out var active) || !active)
                {
                    return new RetResult(false, string.Format(ResUI.MsgInvalidProperty, "tun.enable"));
                }
                if (fileContent.Children.TryGetValue("dns", out var activeDns) && activeDns is YamlMappingNode settings
                    && settings.Children.TryGetValue("enable", out var dnsEnabled)
                    && bool.TryParse(dnsEnabled.ToString(), out var useDns) && !useDns)
                {
                    tunMap.Children["dns-mode"] = new YamlScalarNode("disabled");
                    tunMap.Children["dns-hijack"] = new YamlSequenceNode();
                }
            }
            var txtFileNew = YamlUtils.ToYaml(fileContent).Replace(StringTag, "!!str");
            if (txtFileNew.IsNullOrEmpty())
            {
                return new RetResult(false, ResUI.FailedConversionConfiguration);
            }
            await File.WriteAllTextAsync(fileName, txtFileNew);
            ret.Msg = string.Format(ResUI.SuccessfulConfiguration, node.GetSummary());
            ret.Success = true;
            return ret;
        }
        catch (Exception ex)
        {
            Logging.SaveLog(_tag, ex);
            ret.Msg = ResUI.FailedGenDefaultConfiguration;
            return ret;
        }
    }

    private async Task MixinContent(YamlMappingNode fileContent)
    {
        if (!config.ClashUIItem.EnableMixinContent)
        {
            return;
        }

        var path = Utils.GetConfigPath(Global.ClashMixinConfigFileName);
        if (!File.Exists(path))
        {
            var mixin = EmbedUtils.GetEmbedText(Global.ClashMixinYaml);
            await File.AppendAllTextAsync(path, mixin);
        }

        var txtFile = await File.ReadAllTextAsync(path);

        var mixinContent = YamlUtils.FromYaml(txtFile);
        foreach (var (keyNode, valueNode) in mixinContent.Children)
        {
            if (keyNode is not YamlScalarNode scalarKey)
            {
                continue;
            }
            var key = scalarKey.Value ?? "";
            if ((!isTunEnabled && key == "tun") || (key == "dns"
                && fileContent.Children.TryGetValue("dns", out var profileDns)
                && profileDns is YamlMappingNode { Children.Count: > 0 }))
            {
                continue;
            }

            if (key.StartsWith("prepend-", StringComparison.Ordinal)
                || key.StartsWith("append-", StringComparison.Ordinal)
                || key.StartsWith("removed-", StringComparison.Ordinal))
            {
                ModifyContentMerge(fileContent, key, valueNode);
            }
            else
            {
                fileContent.Children[keyNode] = valueNode;
            }
        }
    }

    private static void ModifyContentMerge(YamlMappingNode fileContent, YamlNode keyNode, YamlNode valueNode)
    {
        if (keyNode is not YamlScalarNode { Value: string key })
        {
            return;
        }

        var blPrepend = false;
        var blRemoved = false;
        string realKey;

        if (key.StartsWith("prepend-", StringComparison.Ordinal))
        {
            blPrepend = true;
            realKey = key["prepend-".Length..];
        }
        else if (key.StartsWith("append-", StringComparison.Ordinal))
        {
            realKey = key["append-".Length..];
        }
        else if (key.StartsWith("removed-", StringComparison.Ordinal))
        {
            blRemoved = true;
            realKey = key["removed-".Length..];
        }
        else
        {
            return;
        }

        var targetKeyNode = new YamlScalarNode(realKey);

        if (!blRemoved && fileContent.Children.TryAdd(targetKeyNode, valueNode))
        {
            return;
        }

        if (!fileContent.Children.TryGetValue(targetKeyNode, out var existingNode) ||
            existingNode is not YamlSequenceNode lstOri ||
            valueNode is not YamlSequenceNode lstValue)
        {
            return;
        }

        if (blRemoved)
        {
            var removePrefixes = lstValue.Children
                .OfType<YamlScalarNode>()
                .Select(s => s.Value)
                .Where(v => !string.IsNullOrEmpty(v))
                .ToList();

            for (var i = lstOri.Children.Count - 1; i >= 0; i--)
            {
                if (lstOri.Children[i] is YamlScalarNode { Value: not null } itemScalar)
                {
                    if (removePrefixes.Any(prefix => itemScalar.Value.StartsWith(prefix!)))
                    {
                        lstOri.Children.RemoveAt(i);
                    }
                }
            }
            return;
        }

        if (blPrepend)
        {
            // Insert in reverse order to maintain original sequence at index 0
            for (var i = lstValue.Children.Count - 1; i >= 0; i--)
            {
                lstOri.Children.Insert(0, lstValue.Children[i]);
            }
        }
        else
        {
            foreach (var item in lstValue.Children)
            {
                lstOri.Children.Add(item);
            }
        }
    }

    private string GetLogLevel(string level)
    {
        if (level == "none")
        {
            return "silent";
        }
        else
        {
            return level;
        }
    }
}
