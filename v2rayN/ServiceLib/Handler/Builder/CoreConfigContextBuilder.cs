namespace ServiceLib.Handler.Builder;

public record CoreConfigContextBuilderResult(CoreConfigContext Context, NodeValidatorResult ValidatorResult)
{
    public bool Success => ValidatorResult.Success;
}

/// <summary>
///     Holds the results of a full context build, including the main context and an optional
///     pre-socks context (e.g. for TUN protection or pre-socks chaining).
/// </summary>
public record CoreConfigContextBuilderAllResult(
    CoreConfigContextBuilderResult MainResult,
    CoreConfigContextBuilderResult? PreSocksResult)
{
    /// <summary>True only when both the main result and (if present) the pre-socks result succeeded.</summary>
    public bool Success => MainResult.Success && (PreSocksResult?.Success ?? true);

    /// <summary>
    ///     Merges all errors and warnings from the main result and the optional pre-socks result
    ///     into a single <see cref="NodeValidatorResult" /> for unified notification.
    /// </summary>
    public NodeValidatorResult CombinedValidatorResult => new(
        [.. MainResult.ValidatorResult.Errors, .. PreSocksResult?.ValidatorResult.Errors ?? []],
        [.. MainResult.ValidatorResult.Warnings, .. PreSocksResult?.ValidatorResult.Warnings ?? []]);
}

public class CoreConfigContextBuilder
{
    /// <summary>
    ///     Builds a <see cref="CoreConfigContext" /> for the given node, resolves its proxy map,
    ///     and processes outbound nodes referenced by routing rules.
    /// </summary>
    public static async Task<CoreConfigContextBuilderResult> Build(Config config, ProfileItem node)
    {
        var context = await CreateContextAsync(config, node);
        var validatorResult = NodeValidatorResult.Empty();
        var (actNode, nodeValidatorResult) = await ResolveNodeAsync(context, node);
        if (!nodeValidatorResult.Success)
        {
            return new CoreConfigContextBuilderResult(context, nodeValidatorResult);
        }

        context = context with { Node = actNode };
        validatorResult.Warnings.AddRange(nodeValidatorResult.Warnings);
        context = await ProcessRoutingAsync(context, validatorResult);
        context = await ProcessCoreVersion(context, validatorResult);
        context = ProcessTunRouteExcludeAddresses(context, config, validatorResult);
        context = ProcessSendThrough(context, validatorResult);
        context = ProcessBindInterface(context, validatorResult);

        return new CoreConfigContextBuilderResult(context, validatorResult);
    }

    private static async Task<CoreConfigContext> CreateContextAsync(Config config, ProfileItem node)
    {
        var runCoreType = AppManager.Instance.GetCoreType(node, node.ConfigType);
        var coreType = runCoreType == ECoreType.sing_box ? ECoreType.sing_box : ECoreType.Xray;
        return new CoreConfigContext
        {
            Node = node,
            RunCoreType = runCoreType,
            AllProxiesMap = [],
            AppConfig = config,
            FullConfigTemplate = await ConfigDbQuery.GetFullConfigTemplateItem(coreType),
            IsTunEnabled = config.TunModeItem.EnableTun,
            SimpleDnsItem = config.SimpleDNSItem,
            ProtectDomainList = [],
            RawDnsItem = await ConfigDbQuery.GetDNSItem(coreType),
            RoutingItem = await ConfigDbHandler.GetDefaultRouting(),
            IsWindows = Utils.IsWindows(),
            IsMacOS = Utils.IsMacOS(),
            IsLinux = Utils.IsLinux(),
            HasGlobalIPv6Address = Utils.HasGlobalIPv6Address(),
            ProtectCoreTypeList = config.TunModeItem.EnableTun ? [ECoreType.Xray, ECoreType.sing_box] : [],
        };
    }

    private static async Task<CoreConfigContext> ProcessRoutingAsync(
        CoreConfigContext context,
        NodeValidatorResult validatorResult)
    {
        if ((context.RoutingItem?.RuleSet.IsNullOrEmpty() ?? true)
            && context.RoutingItem?.FinalOutboundTag.IsNotEmpty() != true)
        {
            return context;
        }

        var routing = context.RoutingItem;
        var rules = JsonUtils.Deserialize<List<RulesItem>>(routing?.RuleSet) ?? [];
        foreach (var ruleItem in rules.Where(ruleItem =>
                     ruleItem.Enabled && !Global.OutboundTags.Contains(ruleItem.OutboundTag)))
        {
            ruleItem.OutboundTag = await ResolveRoutingOutboundAsync(
                context, ruleItem.OutboundTag, ruleItem.Remarks, false, validatorResult);
        }

        if (routing is not null
            && routing.FinalOutboundTag.IsNotEmpty()
            && !Global.OutboundTags.Contains(routing.FinalOutboundTag))
        {
            routing.FinalOutboundTag = await ResolveRoutingOutboundAsync(
                context, routing.FinalOutboundTag, null, true, validatorResult);
        }

        return context;
    }

    private static async Task<string> ResolveRoutingOutboundAsync(
        CoreConfigContext routingContext,
        string? outboundTag,
        string? remarks,
        bool isFinal,
        NodeValidatorResult validatorResult)
    {
        if (outboundTag.IsNullOrEmpty())
        {
            validatorResult.Warnings.Add(string.Format(ResUI.MsgRoutingRuleEmptyOutboundTag, remarks));
            return Global.ProxyTag;
        }

        var ruleOutboundNode = await ConfigDbQuery.GetProfileItemViaRemarks(outboundTag);
        if (ruleOutboundNode == null)
        {
            validatorResult.Warnings.Add(isFinal
                ? string.Format(ResUI.MsgFinalOutboundNodeNotFound, outboundTag)
                : string.Format(ResUI.MsgRoutingRuleOutboundNodeNotFound, remarks, outboundTag));
            return Global.ProxyTag;
        }

        var (actRuleNode, ruleNodeValidatorResult) = await ResolveNodeAsync(routingContext, ruleOutboundNode, false);
        validatorResult.Warnings.AddRange(ruleNodeValidatorResult.Warnings.Select(w => isFinal
            ? string.Format(ResUI.MsgFinalOutboundNodeWarning, outboundTag, w)
            : string.Format(ResUI.MsgRoutingRuleOutboundNodeWarning, remarks, outboundTag, w)));
        if (!ruleNodeValidatorResult.Success)
        {
            validatorResult.Warnings.AddRange(ruleNodeValidatorResult.Errors.Select(e => isFinal
                ? string.Format(ResUI.MsgFinalOutboundNodeError, outboundTag, e)
                : string.Format(ResUI.MsgRoutingRuleOutboundNodeError, remarks, outboundTag, e)));
            return Global.ProxyTag;
        }

        routingContext.AllProxiesMap[$"remark:{outboundTag}"] = actRuleNode;
        return outboundTag;
    }

    private static CoreConfigContext ProcessTunRouteExcludeAddresses(
        CoreConfigContext context,
        Config config,
        NodeValidatorResult validatorResult)
    {
        if (!context.IsTunEnabled || context.AppConfig.TunModeItem.RouteExcludeAddress is not { Count: > 0 })
        {
            return context;
        }

        var appConfig = JsonUtils.DeepCopy(config);
        var routeExcludeAddressList = new List<string>();
        foreach (var addr in context.AppConfig.TunModeItem.RouteExcludeAddress)
        {
            try
            {
                IPNetwork2.Parse(addr);
                routeExcludeAddressList.Add(addr);
            }
            catch
            {
                validatorResult.Warnings.Add(string.Format(ResUI.MsgTunRouteExcludeInvalidAddress, addr));
            }
        }

        appConfig.TunModeItem.RouteExcludeAddress = routeExcludeAddressList;
        return context with { AppConfig = appConfig };
    }

    private static CoreConfigContext ProcessSendThrough(
        CoreConfigContext context,
        NodeValidatorResult validatorResult)
    {
        if (context.AppConfig.CoreBasicItem.SendThrough.IsNullOrEmpty()
            || Utils.IsLocalIP(context.AppConfig.CoreBasicItem.SendThrough))
        {
            return context;
        }

        validatorResult.Warnings.Add(string.Format(ResUI.MsgInvalidProperty, ResUI.TbSettingsSendThrough));
        var appConfig = JsonUtils.DeepCopy(context.AppConfig);
        appConfig.CoreBasicItem.SendThrough = string.Empty;
        return context with { AppConfig = appConfig };
    }

    private static CoreConfigContext ProcessBindInterface(
        CoreConfigContext context,
        NodeValidatorResult validatorResult)
    {
        var bindInterface = context.AppConfig.CoreBasicItem.BindInterface?.TrimEx();
        if (bindInterface.IsNullOrEmpty())
        {
            return context;
        }

        if (NetworkUtils.IsAutoBindInterface(bindInterface))
        {
            bindInterface = NetworkUtils.GetDefaultPhysicalInterfaceName()?.TrimEx();
        }

        if (bindInterface.IsNullOrEmpty()
            || !Utils.ContainsInterfaceName(bindInterface)
            || !(context.IsTunEnabled || context.IsWindows))
        {
            validatorResult.Warnings.Add(string.Format(ResUI.MsgInvalidProperty, ResUI.TbSettingsBindInterface));
            bindInterface = string.Empty;
        }

        var appConfig = JsonUtils.DeepCopy(context.AppConfig);
        appConfig.CoreBasicItem.BindInterface = bindInterface;
        return context with { AppConfig = appConfig };
    }

    private static async Task<CoreConfigContext> ProcessCoreVersion(
        CoreConfigContext context,
        NodeValidatorResult validatorResult)
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        try
        {
            var version = await CoreInfoManager.Instance.GetCoreVersion(context.RunCoreType, cts.Token);
            return context with { CoreVersion = version };
        }
        catch (OperationCanceledException) when (cts.Token.IsCancellationRequested)
        {
            validatorResult.Warnings.Add($"Get core version timeout ({context.RunCoreType})");
        }
        catch (Exception ex)
        {
            validatorResult.Warnings.Add($"Get core version failed ({context.RunCoreType}): {ex.Message}");
        }
        return context;
    }

    // The local outbound connects to 127.0.0.1 using SOCKS5 without authentication.
    private static (int? Port, JsonObject? Inbound) GetLocalSocks(JsonObject json, CoreConfigContext context, int? selected)
    {
        if (json["inbounds"] is not JsonArray inbounds)
        {
            return default;
        }

        var singBox = context.RunCoreType == ECoreType.sing_box;
        (int? Port, JsonObject? Inbound) result = default;
        foreach (var inbound in inbounds.OfType<JsonObject>())
        {
            if (context.InboundProtocol(inbound) is not ("socks" or "mixed")
                || inbound["listen"]?.ToString() is not (null or "" or Global.Loopback or "localhost" or "0.0.0.0")
                || !int.TryParse(inbound[singBox ? "listen_port" : "port"]?.ToString(), out var port)
                || port is < 1 or > 65535 || (selected is not (null or 0) && selected != port))
            {
                continue;
            }
            if (singBox ? inbound["users"] is not (null or JsonArray { Count: 0 })
                : inbound["settings"] is not (null or JsonObject)
                    || inbound["settings"]?["auth"]?.ToString() is not (null or "" or "noauth"))
            {
                continue;
            }
            if (result.Port != null)
            {
                return default;
            }
            result = (port, inbound);
        }
        return result;
    }

    /// <summary>
    ///     Builds the main <see cref="CoreConfigContext" /> for <paramref name="node" /> and, when
    ///     the main build succeeds, also builds the optional pre-socks context required for TUN
    ///     protection or pre-socks proxy chaining.
    /// </summary>
    public static async Task<CoreConfigContextBuilderAllResult> BuildAll(Config config, ProfileItem node)
    {
        var mainResult = await Build(config, node);
        if (!mainResult.Success)
        {
            return new CoreConfigContextBuilderAllResult(mainResult, null);
        }

        var context = mainResult.Context;
        var port = context.Node.PreSocksPort;
        JsonObject? experimental = null;
        var usesDefaultCache = false;
        var useProfileDns = false;
        IReadOnlyList<IPAddress> upstreams = [];
        if (context.Node.ConfigType == EConfigType.Custom
            && context.RunCoreType is ECoreType.Xray or ECoreType.sing_box)
        {
            // A subscription refresh must not replace the config between inspection and launch.
            var path = CoreConfigHandler.GetCustomConfigPath(context.Node.Address);
            try
            {
                var content = await File.ReadAllTextAsync(path);
                // Ambiguous keys can make the inspected listener differ from what the core uses.
                var options = new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowDuplicateProperties = false };
                var json = JsonNode.Parse(content, documentOptions: options) as JsonObject ?? throw new JsonException();
                if (context.RunCoreType == ECoreType.sing_box)
                {
                    experimental = json["experimental"] as JsonObject;
                    if (experimental?["cache_file"] is JsonObject cache && cache["enabled"]?.ToString() == "true")
                    {
                        var file = cache["path"]?.ToString().NullIfEmpty() ?? "cache.db";
                        usesDefaultCache = string.Equals(Path.GetFullPath(file, Utils.GetBinConfigPath()),
                            Utils.GetBinPath("cache.db"), context.IsLinux ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase);
                    }
                }
                var nativeTun = context.IsTunEnabled && context.HasTunInbound(json);
                JsonObject? socks = null;
                if (!nativeTun && (context.IsTunEnabled || port is > 0 and <= 65535))
                {
                    (var selectedPort, socks) = GetLocalSocks(json, context, port);
                    if (context.IsTunEnabled)
                    {
                        port = selectedPort;
                    }
                }

                (var modified, useProfileDns) = CustomProfileDns.Prepare(context, json, socks, nativeTun);
                if (useProfileDns && context.IsTunEnabled)
                {
                    upstreams = CustomProfileDns.GetUpstreamAddresses(json["dns"]!["servers"] as JsonArray).Distinct().ToList();
                }
                context = context with { CustomConfig = modified ? json.ToJsonString() : content };
                mainResult = mainResult with { Context = context };
                if (nativeTun)
                {
                    return new(mainResult, null);
                }
            }
            catch (Exception ex) when (ex is JsonException or InvalidOperationException)
            {
                mainResult.ValidatorResult.Errors.Add(ResUI.ConfigurationFormatIncorrect);
                return new(mainResult, null);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
            {
                mainResult.ValidatorResult.Errors.Add($"{ResUI.FailedReadConfiguration}: {path}");
                return new(mainResult, null);
            }
        }
        if (context.IsTunEnabled && context.Node.ConfigType == EConfigType.Custom
            && context.RunCoreType != ECoreType.mihomo && port is not (> 0 and <= 65535))
        {
            mainResult.ValidatorResult.Errors.Add(CoreConfigHandler.InvalidProperty(ResUI.TbPreSocksPort));
            return new(mainResult, null);
        }

        // Select the discovered port for this launch only, leaving the saved profile alone.
        if (port != context.Node.PreSocksPort)
        {
            var selected = JsonUtils.DeepCopy(context.Node);
            selected.PreSocksPort = port;
            context = context with { Node = selected };
        }
        var preResult = await BuildPreSocksIfNeeded(context);
        if (preResult is null)
        {
            return new CoreConfigContextBuilderAllResult(mainResult, null);
        }

        if (useProfileDns || experimental != null)
        {
            // A delegated resolver owns its entire policy, including hosts and FakeIP.
            var controller = (experimental?["clash_api"] as JsonObject)?["external_controller"]?.ToString();
            preResult = preResult with
            {
                Context = preResult.Context with
                {
                    ProfileOwnsController = controller?.EndsWith($":{AppManager.Instance.StatePort2}", StringComparison.Ordinal) == true,
                    ProfileUsesDefaultCache = usesDefaultCache,
                    ForwardDnsToProfile = useProfileDns,
                    ProfileDnsAddresses = upstreams,
                    SimpleDnsItem = useProfileDns ? new() : preResult.Context.SimpleDnsItem,
                    RawDnsItem = useProfileDns ? null : preResult.Context.RawDnsItem,
                },
            };
        }

        var resolvedMainResult = mainResult with
        {
            Context = mainResult.Context with
            {
                IsTunEnabled = false,
                // main core doesn't handle tun directly when pre-socks is used
                ProtectDomainList = [.. mainResult.Context.ProtectDomainList, .. preResult.Context.ProtectDomainList],
            },
        };
        if (mainResult.Context.IsTunEnabled
            && mainResult.Context.AppConfig.TunModeItem.StrictRoute)
        {
            var appConfig = JsonUtils.DeepCopy(mainResult.Context.AppConfig);
            appConfig.CoreBasicItem.BindInterface = string.Empty;
            appConfig.CoreBasicItem.SendThrough = string.Empty;
            resolvedMainResult = resolvedMainResult with
            {
                Context = resolvedMainResult.Context with
                {
                    AppConfig = appConfig,
                },
            };
        }
        return new CoreConfigContextBuilderAllResult(resolvedMainResult, preResult);
    }

    /// <summary>
    ///     Determines whether a pre-socks context is required for <paramref name="nodeContext" />
    ///     and, if so, builds and returns it. Returns <c>null</c> when no pre-socks core is needed.
    /// </summary>
    private static async Task<CoreConfigContextBuilderResult?> BuildPreSocksIfNeeded(CoreConfigContext nodeContext)
    {
        var config = nodeContext.AppConfig;
        var node = nodeContext.Node;
        var coreType = AppManager.Instance.GetCoreType(node, node.ConfigType);

        var preSocksItem = GetPreSocksItem(config, node, coreType);
        if (preSocksItem != null)
        {
            var preSocksResult = await Build(nodeContext.AppConfig, preSocksItem);

            var protectCoreTypeList =
                new HashSet<ECoreType>(nodeContext.ProtectCoreTypeList) { nodeContext.RunCoreType };

            return preSocksResult with
            {
                Context = preSocksResult.Context with
                {
                    ProtectDomainList =
                    [.. nodeContext.ProtectDomainList, .. preSocksResult.Context.ProtectDomainList],
                    ProtectCoreTypeList = protectCoreTypeList,
                },
            };
        }

        return null;
    }

    /// <summary>
    ///     Resolves a node into the context, optionally wrapping it in a subscription-level proxy chain.
    ///     Returns the effective (possibly replaced) node and the validation result.
    /// </summary>
    public static async Task<(ProfileItem, NodeValidatorResult)> ResolveNodeAsync(CoreConfigContext context,
        ProfileItem node,
        bool includeSubChain = true)
    {
        if (node.IndexId.IsNullOrEmpty())
        {
            return (node, NodeValidatorResult.Empty());
        }

        if (includeSubChain)
        {
            var (virtualChainNode, chainValidatorResult) = await BuildSubscriptionChainNodeAsync(node);
            if (virtualChainNode != null)
            {
                context.AllProxiesMap[virtualChainNode.IndexId] = virtualChainNode;
                var (resolvedNode, resolvedResult) = await ResolveNodeAsync(context, virtualChainNode, false);
                resolvedResult.Warnings.InsertRange(0, chainValidatorResult.Warnings);
                return (resolvedNode, resolvedResult);
            }
            // Chain not built but warnings may still exist (e.g. missing profiles)
            if (chainValidatorResult.Warnings.Count > 0)
            {
                var fillResult = await RegisterNodeAsync(context, node);
                fillResult.Warnings.InsertRange(0, chainValidatorResult.Warnings);
                return (node, fillResult);
            }
        }

        var registerResult = await RegisterNodeAsync(context, node);
        return (node, registerResult);
    }

    /// <summary>
    ///     If the node's subscription defines prev/next profiles, creates a virtual
    ///     <see cref="EConfigType.ProxyChain" /> node that wraps them together.
    ///     Returns <c>null</c> as the chain item when no chain is needed.
    ///     Any warnings (e.g. missing prev/next profile) are returned in the validator result.
    /// </summary>
    private static async Task<(ProfileItem? ChainNode, NodeValidatorResult ValidatorResult)>
        BuildSubscriptionChainNodeAsync(ProfileItem node)
    {
        var result = NodeValidatorResult.Empty();

        if (node.Subid.IsNullOrEmpty() || node.ConfigType == EConfigType.Custom)
        {
            return (null, result);
        }

        var subItem = await ConfigDbQuery.GetSubItem(node.Subid);
        if (subItem == null)
        {
            return (null, result);
        }

        ProfileItem? prevNode = null;
        ProfileItem? nextNode = null;

        if (!subItem.PrevProfile.IsNullOrEmpty())
        {
            prevNode = await ConfigDbQuery.GetProfileItemViaRemarks(subItem.PrevProfile);
            if (prevNode == null)
            {
                result.Warnings.Add(string.Format(ResUI.MsgSubscriptionPrevProfileNotFound, subItem.PrevProfile));
            }
        }
        if (!subItem.NextProfile.IsNullOrEmpty())
        {
            nextNode = await ConfigDbQuery.GetProfileItemViaRemarks(subItem.NextProfile);
            if (nextNode == null)
            {
                result.Warnings.Add(string.Format(ResUI.MsgSubscriptionNextProfileNotFound, subItem.NextProfile));
            }
        }

        if (prevNode is null && nextNode is null)
        {
            return (null, result);
        }

        // Build new proxy chain node
        var chainNode = new ProfileItem
        {
            IndexId = $"inner-{Utils.GetGuid(false)}",
            ConfigType = EConfigType.ProxyChain,
            CoreType = AppManager.Instance.GetCoreType(node, node.ConfigType),
            Remarks = node.Remarks,
        };
        List<string?> childItems = [prevNode?.IndexId, node.IndexId, nextNode?.IndexId];
        var chainExtraItem = chainNode.GetProtocolExtra() with
        {
            GroupType = chainNode.ConfigType.ToString(),
            ChildItems = string.Join(",", childItems.Where(x => !x.IsNullOrEmpty())),
        };
        chainNode.SetProtocolExtra(chainExtraItem);
        return (chainNode, result);
    }

    /// <summary>
    ///     Dispatches registration to either <see cref="RegisterGroupNodeAsync" /> or
    ///     <see cref="RegisterSingleNodeAsync" /> based on the node's config type.
    /// </summary>
    private static async Task<NodeValidatorResult> RegisterNodeAsync(CoreConfigContext context, ProfileItem node)
    {
        if (!node.ConfigType.IsGroupType())
        {
            return await RegisterSingleNodeAsync(context, node);
        }
        return await RegisterGroupNodeAsync(context, node);
    }

    /// <summary>
    ///     Validates a single (non-group) node and, on success, adds it to the proxy map
    ///     and records any domain addresses that should bypass the proxy.
    /// </summary>
    private static async Task<NodeValidatorResult> RegisterSingleNodeAsync(CoreConfigContext context, ProfileItem node)
    {
        if (node.ConfigType.IsGroupType())
        {
            return NodeValidatorResult.Empty();
        }

        var nodeValidatorResult = NodeValidator.Validate(node, context.RunCoreType);

        if (node.ConfigType == EConfigType.Outbound)
        {
            var addressFileName = node.Address;
            if (!File.Exists(addressFileName))
            {
                addressFileName = Utils.GetConfigPath(addressFileName);
            }
            if (!File.Exists(addressFileName))
            {
                nodeValidatorResult.Errors.Add(string.Format(ResUI.MsgCustomOutboundFileNotFound, node.Remarks,
                    addressFileName));
            }
            try
            {
                var fileContent = await File.ReadAllTextAsync(addressFileName);
                context.CustomOutboundContent[node.IndexId] = fileContent;
            }
            catch
            {
                nodeValidatorResult.Errors.Add(string.Format(ResUI.MsgCustomOutboundFileNotFound, node.Remarks,
                    addressFileName));
            }
        }

        var msgs = new List<string>([.. nodeValidatorResult.Errors, .. nodeValidatorResult.Warnings]);
        if (msgs.Count > 0)
        {
            Logging.SaveLog($"{node.Remarks}: {string.Join("; ", msgs)}");
        }
        if (!nodeValidatorResult.Success)
        {
            return nodeValidatorResult;
        }

        context.AllProxiesMap[node.IndexId] = node;

        var address = node.Address;
        if (Utils.IsDomain(address))
        {
            context.ProtectDomainList.Add(address);
        }

        // ech query server name protect
        if (!node.EchConfigList.IsNullOrEmpty())
        {
            var echQuerySni = node.Sni;
            if (node.StreamSecurity == Global.StreamSecurity
                && node.EchConfigList.Contains("://"))
            {
                var idx = node.EchConfigList.IndexOf('+');
                echQuerySni = idx > 0 ? node.EchConfigList[..idx] : node.Sni;
            }

            if (Utils.IsDomain(echQuerySni))
            {
                context.ProtectDomainList.Add(echQuerySni);
            }
        }

        // xhttp downloadSettings address protect
        var dAddr = JsonUtils.ParseJson(node.GetTransportExtra().XhttpExtra)
            .GetString("downloadSettings.address");
        if (!string.IsNullOrEmpty(dAddr) && Utils.IsDomain(dAddr))
        {
            context.ProtectDomainList.Add(dAddr);
        }

        return nodeValidatorResult;
    }

    /// <summary>
    ///     Registers a group node after normalising nested, single-node and duplicate children.
    /// </summary>
    private static async Task<NodeValidatorResult> RegisterGroupNodeAsync(CoreConfigContext context,
        ProfileItem node)
    {
        if (!node.ConfigType.IsGroupType())
        {
            return NodeValidatorResult.Empty();
        }

        var (entries, validatorResult) = await ResolveGroupAsync(context, node,
            [], [node.IndexId], []);
        if (!validatorResult.Success)
        {
            return validatorResult;
        }

        var childIndexIdList = entries.Select(entry => MaterializeEntry(context, entry).IndexId).ToList();
        node.SetProtocolExtra(node.GetProtocolExtra() with { ChildItems = Utils.List2String(childIndexIdList) });
        context.AllProxiesMap[node.IndexId] = node;
        return validatorResult;
    }

    private static async Task<(List<GroupEntry> Entries, NodeValidatorResult ValidatorResult)> ResolveGroupAsync(
        CoreConfigContext context, ProfileItem group, HashSet<string> globalVisited,
        HashSet<string> ancestors, Dictionary<string, List<GroupEntry>> resolvedGroupCache)
    {
        if (resolvedGroupCache.TryGetValue(group.IndexId, out var cached))
        {
            return (cached, NodeValidatorResult.Empty());
        }

        var (groupChildList, _) = await GroupProfileManager.GetChildProfileItems(group);
        var entries = new List<GroupEntry>();
        var validatorResult = NodeValidatorResult.Empty();
        foreach (var childNode in groupChildList)
        {
            if (ancestors.Contains(childNode.IndexId))
            {
                validatorResult.Errors.Add(
                    string.Format(ResUI.MsgGroupCycleDependency, group.Remarks, childNode.Remarks));
                continue;
            }

            if (!childNode.ConfigType.IsGroupType())
            {
                if (!globalVisited.Contains(childNode.IndexId))
                {
                    var childNodeResult = await RegisterSingleNodeAsync(context, childNode);
                    AddChildMessages(validatorResult, childNodeResult, false, group, childNode);
                    if (!childNodeResult.Success)
                    {
                        continue;
                    }
                    globalVisited.Add(childNode.IndexId);
                }
                entries.Add(new GroupEntry(childNode.IndexId,
                    context.AllProxiesMap.GetValueOrDefault(childNode.IndexId) ?? childNode));
                continue;
            }

            var childGroupResult = await ResolveGroupAsync(context, childNode, globalVisited,
                [.. ancestors, childNode.IndexId], resolvedGroupCache);
            AddChildMessages(validatorResult, childGroupResult.ValidatorResult, true, group, childNode);
            if (!childGroupResult.ValidatorResult.Success)
            {
                continue;
            }

            if (childNode.ConfigType == group.ConfigType)
            {
                entries.AddRange(childGroupResult.Entries);
            }
            else if (childGroupResult.Entries.Count == 1)
            {
                entries.Add(childGroupResult.Entries[0]);
            }
            else
            {
                entries.Add(new GroupEntry(childNode.IndexId, Policy: childNode, Children: childGroupResult.Entries));
            }
        }

        entries = NormalizeGroupEntries(group, entries, validatorResult);
        if (entries.Count == 0)
        {
            validatorResult.Errors.Add(string.Format(ResUI.MsgGroupNoValidChildNode, group.Remarks));
            return (entries, validatorResult);
        }

        validatorResult.Warnings.AddRange(validatorResult.Errors);
        validatorResult.Errors.Clear();
        resolvedGroupCache[group.IndexId] = entries;
        return (entries, validatorResult);
    }

    private static void AddChildMessages(NodeValidatorResult destination, NodeValidatorResult source, bool isGroup,
        ProfileItem group, ProfileItem child)
    {
        destination.Warnings.AddRange(source.Warnings.Select(w =>
            string.Format(isGroup ? ResUI.MsgGroupChildGroupNodeWarning : ResUI.MsgGroupChildNodeWarning,
                group.Remarks, child.Remarks, w)));
        destination.Errors.AddRange(source.Errors.Select(e =>
            string.Format(isGroup ? ResUI.MsgGroupChildGroupNodeError : ResUI.MsgGroupChildNodeError,
                group.Remarks, child.Remarks, e)));
    }

    /// <summary>
    ///     Normalises children by group type, pruning PolicyGroup children conflicting with neighbors.
    /// </summary>
    private static List<GroupEntry> NormalizeGroupEntries(ProfileItem group, List<GroupEntry> entries,
        NodeValidatorResult validatorResult)
    {
        if (group.ConfigType != EConfigType.ProxyChain)
        {
            return DeduplicateEntries(entries, group.ConfigType);
        }

        while (true)
        {
            var deduplicated = DeduplicateEntries(entries, EConfigType.ProxyChain);
            var changed = deduplicated.Count != entries.Count;
            entries = deduplicated;

            var nextEntries = new List<GroupEntry>(entries.Count);
            for (var i = 0; i < entries.Count; i++)
            {
                var entry = entries[i];
                if (entry.Policy?.ConfigType != EConfigType.PolicyGroup)
                {
                    nextEntries.Add(entry);
                    continue;
                }

                var forbiddenKeys = nextEntries.Count > 0
                    ? GetChainNeighborKeys(nextEntries[^1])
                    : new HashSet<string>(StringComparer.Ordinal);
                if (i + 1 < entries.Count && entries[i + 1].Item is not null)
                {
                    forbiddenKeys.Add(entries[i + 1].Key);
                }

                var children = entry.Children!;
                var filteredEntries = children.Where(child => !forbiddenKeys.Contains(child.Key)).ToList();
                if (filteredEntries.Count == children.Count)
                {
                    nextEntries.Add(entry);
                    continue;
                }

                changed = true;
                if (filteredEntries.Count > 0)
                {
                    nextEntries.Add(filteredEntries.Count == 1
                        ? filteredEntries[0]
                        : entry with { Children = filteredEntries });
                }
            }

            entries = nextEntries;
            if (!changed)
            {
                break;
            }
        }

        foreach (var grouping in entries.Select((entry, index) => (entry, index))
                     .GroupBy(x => x.entry.Key, StringComparer.Ordinal))
        {
            var indexes = grouping.Select(x => x.index).ToList();
            if (indexes.Where((index, i) => i > 0 && index - indexes[i - 1] > 1).Any())
            {
                validatorResult.Warnings.Add(string.Format(ResUI.MsgGroupChainDuplicateNodeWarning,
                    group.Remarks, grouping.First().entry.DisplayName));
            }
        }
        return entries;
    }

    private static HashSet<string> GetChainNeighborKeys(GroupEntry entry)
    {
        return entry.Policy?.ConfigType == EConfigType.PolicyGroup
            ? entry.Children!.Select(child => child.Key).ToHashSet(StringComparer.Ordinal)
            : [entry.Key];
    }

    private static List<GroupEntry> DeduplicateEntries(List<GroupEntry> entries, EConfigType groupType)
    {
        return groupType switch
        {
            EConfigType.PolicyGroup => entries.DistinctBy(child => child.Key, StringComparer.Ordinal).ToList(),
            EConfigType.ProxyChain => entries.Where((child, index) => index == 0 || entries[index - 1].Key != child.Key)
                .ToList(),
            _ => entries,
        };
    }

    private static ProfileItem MaterializeEntry(CoreConfigContext context, GroupEntry entry)
    {
        if (entry.Item is not null)
        {
            return entry.Item;
        }

        var sourceGroup = entry.Policy!;
        var childIndexIdList = entry.Children!.Select(child => MaterializeEntry(context, child).IndexId).ToList();
        var virtualGroup = JsonUtils.DeepCopy(sourceGroup) ?? new ProfileItem
        {
            ConfigType = sourceGroup.ConfigType,
            CoreType = sourceGroup.CoreType,
            Remarks = sourceGroup.Remarks,
        };
        virtualGroup.IndexId = $"inner-{Utils.GetGuid(false)}";
        virtualGroup.CoreType ??= context.RunCoreType;
        virtualGroup.SetProtocolExtra(sourceGroup.GetProtocolExtra() with
        {
            GroupType = sourceGroup.ConfigType.ToString(),
            ChildItems = Utils.List2String(childIndexIdList),
            SubChildItems = null,
            Filter = null,
        });
        context.AllProxiesMap[virtualGroup.IndexId] = virtualGroup;
        return virtualGroup;
    }

    /// <summary>
    ///     Get a SOCKS server profile for pre-SOCKS functionality
    ///     Used when TUN mode is enabled or when a custom config has a pre-SOCKS port
    /// </summary>
    /// <param name="config">Current configuration</param>
    /// <param name="node">Server node that might need pre-SOCKS</param>
    /// <param name="coreType">Core type being used</param>
    /// <returns>A SOCKS profile item or null if not needed</returns>
    private static ProfileItem? GetPreSocksItem(Config config, ProfileItem node, ECoreType coreType)
    {
        ProfileItem? itemSocks = null;
        var enableLegacyProtect = config.TunModeItem.EnableLegacyProtect;
        if (node.ConfigType != EConfigType.Custom
            && coreType != ECoreType.sing_box
            && config.TunModeItem.EnableTun
            && enableLegacyProtect)
        {
            itemSocks = new ProfileItem
            {
                CoreType = ECoreType.sing_box,
                ConfigType = EConfigType.SOCKS,
                Address = Global.Loopback,
                Port = ConfigTextHandler.GetLocalPort(),
            };
        }
        else if (node.ConfigType == EConfigType.Custom
                 && node.PreSocksPort is > 0 and <= 65535)
        {
            var customPreCoreType = AppManager.Instance.GetCoreType(null, EConfigType.Custom);
            var preCoreType = (enableLegacyProtect && config.TunModeItem.EnableTun)
                ? ECoreType.sing_box
                : customPreCoreType;
            itemSocks = new ProfileItem
            {
                CoreType = preCoreType,
                ConfigType = EConfigType.SOCKS,
                Address = Global.Loopback,
                Port = node.PreSocksPort.Value,
            };
        }
        return itemSocks;
    }

    private sealed record GroupEntry(
        string Key,
        ProfileItem? Item = null,
        ProfileItem? Policy = null,
        List<GroupEntry>? Children = null)
    {
        public string DisplayName => (Item?.Remarks ?? Policy?.Remarks).NullIfEmpty() ?? Key;
    }
}
