namespace ServiceLib.Handler;

/// <summary>
/// Detects profiles that the Xray core refuses to load.
/// <para>
/// infra/conf validates every outbound: when a VLESS outbound has neither transport security
/// (TLS/REALITY/...) nor its own encryption, and a Trojan outbound has no transport security,
/// the server address must be a private IP or a private domain. Otherwise the whole config file
/// fails with "vless without TLS or other encryption is prohibited unless the server address is a
/// private IP or domain" (or the Trojan equivalent).
/// </para>
/// <para>
/// Free subscription sources ship many such nodes and a single one of them aborts the generated
/// config, so the speed test and the running core fail for every other node as well.
/// </para>
/// </summary>
internal static class XrayProfileCompat
{
    // common/geodata/consts.go, privateDomainMatcher
    private static readonly string[] _privateDomains =
    [
        "lan", "localdomain", "example", "invalid", "localhost", "test", "local", "home.arpa", "internal"
    ];

    /// <summary>
    /// Whether the core would reject this single (non group) profile.
    /// </summary>
    public static bool IsUnsupportedProfile(ProfileItem? profile)
    {
        if (profile is null || HasTransportSecurity(profile))
        {
            return false;
        }

        if (profile.ConfigType == EConfigType.VLESS)
        {
            // VLESS native encryption satisfies the core as well.
            var encryption = profile.GetProtocolExtra().VlessEncryption;
            if (!encryption.IsNullOrEmpty() && encryption != Global.None)
            {
                return false;
            }
        }
        else if (profile.ConfigType != EConfigType.Trojan)
        {
            return false;
        }

        return RequiresTransportSecurity(profile.Address);
    }

    public static bool IsUnsupportedForCore(ProfileItem? profile, ECoreType coreType)
        => coreType == ECoreType.Xray && IsUnsupportedProfile(profile);

    /// <summary>
    /// Import-time variant. Only VLESS can be judged from a raw share link: Trojan gets its default
    /// TLS later, in AddTrojanServer, so a plain trojan link is not invalid yet.
    /// </summary>
    public static bool IsUnsupportedBeforeAdd(ProfileItem? profile)
        => profile is not null
           && profile.ConfigType == EConfigType.VLESS
           && AppManager.Instance.GetCoreType(profile, profile.ConfigType) == ECoreType.Xray
           && IsUnsupportedProfile(profile);

    private static bool HasTransportSecurity(ProfileItem profile)
    {
        var security = profile.StreamSecurity;
        return !security.IsNullOrEmpty() && security != Global.None;
    }

    /// <summary>
    /// Strips the profiles that Xray rejects from the speed-test context and marks the matching
    /// test items as not testable. Persisted profiles and policy groups are never modified.
    /// </summary>
    public static (CoreConfigContext Context, HashSet<string> UnusableTestIds) FilterUnusableTestItems(
        CoreConfigContext context,
        List<ServerTestItem> selecteds)
    {
        var unusableTestIds = new HashSet<string>(StringComparer.Ordinal);
        if (context.RunCoreType != ECoreType.Xray)
        {
            return (context, unusableTestIds);
        }

        // Only groups are rewritten below, so leaves can be shared with the original map.
        var profiles = new Dictionary<string, ProfileItem>(context.AllProxiesMap.Comparer);
        foreach (var (key, value) in context.AllProxiesMap)
        {
            profiles[key] = value.ConfigType.IsGroupType()
                ? JsonUtils.DeepCopy(value) ?? value
                : value;
        }
        var visiting = new HashSet<string>(StringComparer.Ordinal);
        var resolved = new Dictionary<string, bool>(StringComparer.Ordinal);

        bool CanUse(ProfileItem profile)
        {
            if (!profile.ConfigType.IsGroupType())
            {
                return !IsUnsupportedProfile(profile);
            }

            if (resolved.TryGetValue(profile.IndexId, out var cached))
            {
                return cached;
            }
            if (!visiting.Add(profile.IndexId))
            {
                return false;
            }

            var childIds = Utils.String2List(profile.GetProtocolExtra().ChildItems) ?? [];
            var usableChildIds = new List<string>();
            var isChain = profile.ConfigType == EConfigType.ProxyChain;
            var allChainHopsUsable = true;
            foreach (var childId in childIds)
            {
                if (!profiles.TryGetValue(childId, out var child))
                {
                    if (isChain)
                    {
                        allChainHopsUsable = false;
                    }
                    continue;
                }

                if (CanUse(child))
                {
                    usableChildIds.Add(childId);
                }
                else if (isChain)
                {
                    // A chain cannot work when one of its required hops is invalid.
                    allChainHopsUsable = false;
                }
            }

            visiting.Remove(profile.IndexId);
            var usable = isChain
                ? allChainHopsUsable && usableChildIds.Count == childIds.Count
                : usableChildIds.Count > 0;
            if (usable && !isChain)
            {
                profile.SetProtocolExtra(profile.GetProtocolExtra() with
                {
                    ChildItems = Utils.List2String(usableChildIds),
                });
            }
            resolved[profile.IndexId] = usable;
            return usable;
        }

        var unusableIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var testItem in selecteds)
        {
            if (testItem.IndexId.IsNullOrEmpty())
            {
                continue;
            }

            var actualId = context.ServerTestItemMap.GetValueOrDefault(testItem.IndexId, testItem.IndexId);
            if (!profiles.TryGetValue(actualId, out var profile))
            {
                // Not part of the map (for example a group built for this test only).
                profile = testItem.Profile.ConfigType.IsGroupType()
                    ? JsonUtils.DeepCopy(testItem.Profile) ?? testItem.Profile
                    : testItem.Profile;
                profiles[actualId] = profile;
            }

            if (CanUse(profile))
            {
                continue;
            }

            testItem.AllowTest = false;
            unusableIds.Add(actualId);
            unusableTestIds.Add(testItem.IndexId);
            Logging.SaveLog($"XrayProfileCompat: skipping unsupported speed-test profile: {profile.Remarks} ({profile.ConfigType}).");
        }

        // Entries that cannot be used are dropped so that the config generator skips them and
        // policy groups are expanded without them.
        foreach (var unusableId in unusableIds)
        {
            profiles.Remove(unusableId);
        }

        return (context with { AllProxiesMap = profiles }, unusableTestIds);
    }

    /// <summary>
    /// Describes why the given node cannot be used by the running core, or returns false when it
    /// can be used (possibly after dropping unusable members of a policy group).
    /// </summary>
    public static bool TryDescribeUnsupported(
        ProfileItem? node,
        IReadOnlyDictionary<string, ProfileItem> allProxies,
        ECoreType coreType,
        out string remarks)
    {
        remarks = string.Empty;
        if (coreType != ECoreType.Xray || node is null)
        {
            return false;
        }

        if (!node.ConfigType.IsGroupType())
        {
            if (!IsUnsupportedProfile(node))
            {
                return false;
            }
            remarks = node.Remarks;
            return true;
        }

        var childProfiles = new List<ProfileItem>();
        CollectLeaves(node, allProxies, childProfiles, []);
        if (childProfiles.Count == 0)
        {
            return false;
        }

        var unsupported = childProfiles.Where(IsUnsupportedProfile).ToList();
        if (unsupported.Count == 0)
        {
            return false;
        }

        // A chain needs every hop, a policy group only needs one usable member.
        if (node.ConfigType == EConfigType.ProxyChain || unsupported.Count == childProfiles.Count)
        {
            remarks = string.Join(", ", unsupported.Select(it => it.Remarks).Distinct());
            return true;
        }

        return false;
    }

    private static void CollectLeaves(
        ProfileItem node,
        IReadOnlyDictionary<string, ProfileItem> allProxies,
        List<ProfileItem> leaves,
        HashSet<string> visited)
    {
        if (!visited.Add(node.IndexId))
        {
            return;
        }

        if (!node.ConfigType.IsGroupType())
        {
            leaves.Add(node);
            return;
        }

        foreach (var childId in Utils.String2List(node.GetProtocolExtra().ChildItems) ?? [])
        {
            if (allProxies.TryGetValue(childId, out var child))
            {
                CollectLeaves(child, allProxies, leaves, visited);
            }
        }
    }

    /// <summary>
    /// Mirrors infra/conf.requiresTransportSecurity: public addresses need TLS, private ones do not.
    /// </summary>
    private static bool RequiresTransportSecurity(string? address)
    {
        if (address.IsNullOrEmpty())
        {
            return true;
        }

        var host = address.Trim();
        if (host.Length > 2 && host[0] == '[' && host[^1] == ']')
        {
            host = host[1..^1];
        }

        if (IPAddress.TryParse(host, out var ip))
        {
            return !IsPrivateAddress(ip);
        }

        return !IsPrivateDomain(host);
    }

    private static bool IsPrivateAddress(IPAddress ip)
    {
        if (IPAddress.IsLoopback(ip) || ip.IsIPv6LinkLocal || ip.Equals(IPAddress.Any) || ip.Equals(IPAddress.IPv6Any))
        {
            return true;
        }

        if (ip.IsIPv4MappedToIPv6)
        {
            ip = ip.MapToIPv4();
        }

        var bytes = ip.GetAddressBytes();
        if (ip.AddressFamily == AddressFamily.InterNetwork)
        {
            return bytes[0] switch
            {
                0 or 10 or 127 => true,
                100 => bytes[1] >= 64 && bytes[1] <= 127, // 100.64.0.0/10 shared address space
                169 => bytes[1] == 254, // 169.254.0.0/16 link local
                172 => bytes[1] >= 16 && bytes[1] <= 31, // 172.16.0.0/12
                192 => bytes[1] == 168, // 192.168.0.0/16
                _ => false,
            };
        }

        // fc00::/7 unique local
        return (bytes[0] & 0xfe) == 0xfc;
    }

    private static bool IsPrivateDomain(string host)
    {
        var domain = host.TrimEnd('.').ToLowerInvariant();
        if (domain.IsNullOrEmpty())
        {
            return true;
        }

        // Dotless host names are private by definition in the core.
        if (!domain.Contains('.'))
        {
            return true;
        }

        foreach (var privateDomain in _privateDomains)
        {
            if (domain.Equals(privateDomain, StringComparison.Ordinal)
                || domain.EndsWith("." + privateDomain, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }
}
