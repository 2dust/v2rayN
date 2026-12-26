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

        var preResult = await BuildPreSocksIfNeeded(mainResult.Context);
        if (preResult is null)
        {
            return new CoreConfigContextBuilderAllResult(mainResult, null);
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
        var xhttpExtra = node.GetTransportExtra().XhttpExtra;
        if (!string.IsNullOrEmpty(xhttpExtra)
            && JsonUtils.ParseJson(xhttpExtra) is JsonObject extra
            && extra.TryGetPropertyValue("downloadSettings", out var dsNode)
            && dsNode is JsonObject downloadSettings
            && downloadSettings.TryGetPropertyValue("address", out var dAddrNode)
            && dAddrNode is JsonValue dAddrValue
            && dAddrValue.TryGetValue(out string? dAddr)
            && !string.IsNullOrEmpty(dAddr)
            && Utils.IsDomain(dAddr))
        {
            context.ProtectDomainList.Add(dAddr);
        }

        return nodeValidatorResult;
    }

    /// <summary>
    ///     Entry point for registering a group node. Normalises the group tree before adding it
    ///     to the proxy map: nested groups with the same config type are merged, single-node
    ///     groups are flattened to their only child, and duplicates are removed according to
    ///     the group type.
    /// </summary>
    private static async Task<NodeValidatorResult> RegisterGroupNodeAsync(CoreConfigContext context,
        ProfileItem node)
    {
        if (!node.ConfigType.IsGroupType())
        {
            return NodeValidatorResult.Empty();
        }

        var globalVisited = new HashSet<string>();
        var ancestors = new HashSet<string> { node.IndexId };
        var resolvedGroupCache = new Dictionary<string, GroupResolveResult>();
        var resolveResult = await ResolveGroupAsync(context, node, globalVisited, ancestors, resolvedGroupCache);
        if (!resolveResult.Success)
        {
            return resolveResult.ValidatorResult;
        }

        var childIndexIdList = resolveResult.Entries
            .Select(entry => MaterializeEntry(context, entry).IndexId)
            .ToList();
        node.SetProtocolExtra(node.GetProtocolExtra() with { ChildItems = Utils.List2String(childIndexIdList) });
        context.AllProxiesMap[node.IndexId] = node;
        return resolveResult.ValidatorResult;
    }

    /// <summary>
    ///     A resolved child entry of a group. <paramref name="Item" /> holds a concrete profile
    ///     (a leaf or a materialized virtual group). <paramref name="PendingGroup" /> holds a
    ///     nested group whose children still need to be materialized as a virtual group.
    ///     <paramref name="DedupKey" /> identifies the effective origin for deduplication.
    /// </summary>
    private sealed record GroupEntry(string DedupKey, ProfileItem? Item, PendingGroupEntry? PendingGroup);

    private sealed record PendingGroupEntry(ProfileItem SourceGroup, IReadOnlyList<GroupEntry> Entries);

    private sealed record GroupResolveResult(List<GroupEntry> Entries, NodeValidatorResult ValidatorResult)
    {
        public bool Success => ValidatorResult.Success;
    }

    /// <summary>
    ///     Resolves the effective children of a group in declaration order.
    ///     - Children that are groups with the same config type are merged into the current group.
    ///     - Children that are groups with a different config type are kept as one entry; a
    ///       single-node group is flattened to its only child, otherwise it becomes one virtual
    ///       group at parent level when materialized.
    ///     - Duplicates follow the group type rule: PolicyGroup removes all duplicates while
    ///       ProxyChain removes only adjacent duplicates.
    /// </summary>
    private static async Task<GroupResolveResult> ResolveGroupAsync(
        CoreConfigContext context,
        ProfileItem group,
        HashSet<string> globalVisited,
        HashSet<string> ancestors,
        Dictionary<string, GroupResolveResult> resolvedGroupCache)
    {
        if (resolvedGroupCache.TryGetValue(group.IndexId, out var cached))
        {
            return new GroupResolveResult(cached.Entries, NodeValidatorResult.Empty());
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
                if (globalVisited.Contains(childNode.IndexId))
                {
                    entries.Add(new GroupEntry(childNode.IndexId,
                        context.AllProxiesMap.GetValueOrDefault(childNode.IndexId) ?? childNode, null));
                    continue;
                }

                var childNodeResult = await RegisterSingleNodeAsync(context, childNode);
                validatorResult.Warnings.AddRange(childNodeResult.Warnings.Select(w =>
                    string.Format(ResUI.MsgGroupChildNodeWarning, group.Remarks, childNode.Remarks, w)));
                validatorResult.Errors.AddRange(childNodeResult.Errors.Select(e =>
                    string.Format(ResUI.MsgGroupChildNodeError, group.Remarks, childNode.Remarks, e)));
                if (!childNodeResult.Success)
                {
                    continue;
                }

                globalVisited.Add(childNode.IndexId);
                entries.Add(new GroupEntry(childNode.IndexId,
                    context.AllProxiesMap.GetValueOrDefault(childNode.IndexId) ?? childNode, null));
                continue;
            }

            var newAncestors = new HashSet<string>(ancestors) { childNode.IndexId };
            var childGroupResult =
                await ResolveGroupAsync(context, childNode, globalVisited, newAncestors, resolvedGroupCache);
            validatorResult.Warnings.AddRange(childGroupResult.ValidatorResult.Warnings.Select(w =>
                string.Format(ResUI.MsgGroupChildGroupNodeWarning, group.Remarks, childNode.Remarks, w)));
            validatorResult.Errors.AddRange(childGroupResult.ValidatorResult.Errors.Select(e =>
                string.Format(ResUI.MsgGroupChildGroupNodeError, group.Remarks, childNode.Remarks, e)));
            if (!childGroupResult.Success)
            {
                continue;
            }

            if (childNode.ConfigType == group.ConfigType)
            {
                entries.AddRange(childGroupResult.Entries);
                continue;
            }

            if (childGroupResult.Entries.Count == 1)
            {
                entries.Add(childGroupResult.Entries[0]);
                continue;
            }

            entries.Add(new GroupEntry(childNode.IndexId, null,
                new PendingGroupEntry(childNode, childGroupResult.Entries)));
        }

        entries = group.ConfigType == EConfigType.ProxyChain
            ? NormalizeProxyChainEntries(entries)
            : DeduplicateGroupEntries(entries, group.ConfigType);
        if (group.ConfigType == EConfigType.ProxyChain)
        {
            validatorResult.Warnings.AddRange(GetProxyChainDuplicateNodeWarnings(group, entries));
        }

        if (entries.Count == 0)
        {
            validatorResult.Errors.Add(string.Format(ResUI.MsgGroupNoValidChildNode, group.Remarks));
            return new GroupResolveResult(entries, validatorResult);
        }

        validatorResult.Warnings.AddRange(validatorResult.Errors);
        validatorResult.Errors.Clear();
        var result = new GroupResolveResult(entries, validatorResult);
        resolvedGroupCache[group.IndexId] = result;
        return result;
    }

    /// <summary>
    ///     Normalises a ProxyChain: removes adjacent duplicates, then prunes PolicyGroup children
    ///     whose elements conflict with adjacent chain entries. Repeat until stable because
    ///     dropping or collapsing one entry can create new adjacencies.
    /// </summary>
    private static List<GroupEntry> NormalizeProxyChainEntries(List<GroupEntry> entries)
    {
        while (true)
        {
            var deduplicated = DeduplicateGroupEntries(entries, EConfigType.ProxyChain);
            var changed = deduplicated.Count != entries.Count;
            entries = deduplicated;

            var result = new List<GroupEntry>(entries.Count);
            for (var i = 0; i < entries.Count; i++)
            {
                var entry = entries[i];
                if (entry.PendingGroup?.SourceGroup.ConfigType == EConfigType.PolicyGroup)
                {
                    var forbiddenKeys = new HashSet<string>(StringComparer.Ordinal);
                    if (result.Count > 0)
                    {
                        AddChainNeighborKeys(result[^1], forbiddenKeys);
                    }
                    if (i + 1 < entries.Count && entries[i + 1].Item is not null)
                    {
                        forbiddenKeys.Add(entries[i + 1].DedupKey);
                    }

                    if (forbiddenKeys.Count > 0)
                    {
                        var filteredEntries = entry.PendingGroup.Entries
                            .Where(child => !forbiddenKeys.Contains(child.DedupKey))
                            .ToList();
                        if (filteredEntries.Count != entry.PendingGroup.Entries.Count)
                        {
                            changed = true;
                            if (filteredEntries.Count == 1)
                            {
                                result.Add(filteredEntries[0]);
                            }
                            else if (filteredEntries.Count > 1)
                            {
                                result.Add(entry with
                                {
                                    PendingGroup = entry.PendingGroup with { Entries = filteredEntries },
                                });
                            }
                            continue;
                        }
                    }
                }
                result.Add(entry);
            }

            entries = result;
            if (!changed)
            {
                return entries;
            }
        }
    }

    private static void AddChainNeighborKeys(GroupEntry entry, HashSet<string> keys)
    {
        if (entry.PendingGroup?.SourceGroup.ConfigType == EConfigType.PolicyGroup)
        {
            foreach (var child in entry.PendingGroup.Entries)
            {
                keys.Add(child.DedupKey);
            }
            return;
        }
        keys.Add(entry.DedupKey);
    }

    private static IEnumerable<string> GetProxyChainDuplicateNodeWarnings(ProfileItem group, List<GroupEntry> entries)
    {
        var positionsByKey = new Dictionary<string, List<int>>(StringComparer.Ordinal);
        for (var i = 0; i < entries.Count; i++)
        {
            if (!positionsByKey.TryGetValue(entries[i].DedupKey, out var positions))
            {
                positions = [];
                positionsByKey[entries[i].DedupKey] = positions;
            }
            positions.Add(i);
        }

        foreach (var positions in positionsByKey.Values)
        {
            var hasNonAdjacentDuplicate = false;
            for (var i = 1; i < positions.Count; i++)
            {
                if (positions[i] - positions[i - 1] > 1)
                {
                    hasNonAdjacentDuplicate = true;
                    break;
                }
            }
            if (!hasNonAdjacentDuplicate)
            {
                continue;
            }

            var nodeName = GetEntryDisplayName(entries[positions[0]]);
            yield return string.Format(ResUI.MsgGroupChainDuplicateNodeWarning, group.Remarks, nodeName);
        }
    }

    private static string GetEntryDisplayName(GroupEntry entry)
    {
        var name = entry.Item?.Remarks ?? entry.PendingGroup?.SourceGroup.Remarks;
        return name.IsNullOrEmpty() ? entry.DedupKey : name;
    }

    private static List<GroupEntry> DeduplicateGroupEntries(List<GroupEntry> entries, EConfigType groupType)
    {
        if (entries.Count <= 1)
        {
            return entries;
        }

        var result = new List<GroupEntry>(entries.Count);
        switch (groupType)
        {
            case EConfigType.PolicyGroup:
            {
                var seen = new HashSet<string>(StringComparer.Ordinal);
                foreach (var entry in entries)
                {
                    if (seen.Add(entry.DedupKey))
                    {
                        result.Add(entry);
                    }
                }
                break;
            }
            case EConfigType.ProxyChain:
            {
                foreach (var entry in entries)
                {
                    if (result.Count > 0 && result[^1].DedupKey == entry.DedupKey)
                    {
                        continue;
                    }
                    result.Add(entry);
                }
                break;
            }
            default:
                result.AddRange(entries);
                break;
        }
        return result;
    }

    private static ProfileItem MaterializeEntry(CoreConfigContext context, GroupEntry entry)
    {
        if (entry.Item is not null)
        {
            return entry.Item;
        }

        var (sourceGroup, iReadOnlyList) = entry.PendingGroup!;
        var childIndexIdList = iReadOnlyList
            .Select(child => MaterializeEntry(context, child).IndexId)
            .ToList();
        var virtualGroup = JsonUtils.DeepCopy(sourceGroup);
        if (virtualGroup is null)
        {
            virtualGroup = new ProfileItem
            {
                ConfigType = sourceGroup.ConfigType,
                CoreType = sourceGroup.CoreType,
                Remarks = sourceGroup.Remarks,
            };
        }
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
                Port = AppManager.Instance.GetLocalPort(EInboundProtocol.socks),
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
}
