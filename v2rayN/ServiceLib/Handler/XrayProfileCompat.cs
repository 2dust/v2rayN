namespace ServiceLib.Handler;

/// <summary>
/// Detects the profiles the Xray core refuses to load. infra/conf requires transport security
/// (or VLESS native encryption) unless the address is a private IP or a private domain, and a
/// single offending outbound aborts the whole config file.
/// </summary>
internal static class XrayProfileCompat
{
    // common/geodata/consts.go, privateDomainMatcher
    private static readonly string[] _privateDomains =
        ["lan", "localdomain", "example", "invalid", "localhost", "test", "local", "home.arpa", "internal"];

    /// <summary>
    /// Whether the core would reject this profile. A group is unusable without a usable member,
    /// a chain without every hop.
    /// </summary>
    public static bool IsUnsupported(
        ProfileItem? profile,
        IReadOnlyDictionary<string, ProfileItem>? allProxies = null,
        HashSet<string>? visited = null)
    {
        if (profile is null)
        {
            return false;
        }
        if (!profile.ConfigType.IsGroupType())
        {
            return IsUnsupportedNode(profile);
        }
        if (allProxies is null || !(visited ??= []).Add(profile.IndexId))
        {
            return false;
        }

        var childIds = Utils.String2List(profile.GetProtocolExtra().ChildItems) ?? [];
        var usable = childIds.Count(it => allProxies.TryGetValue(it, out var child) && !IsUnsupported(child, allProxies, visited));
        return usable == 0 || (profile.ConfigType == EConfigType.ProxyChain && usable < childIds.Count);
    }

    /// <summary>
    /// Import-time check. Only VLESS can be judged from a share link: Trojan gets its default TLS
    /// later, when the server is added.
    /// </summary>
    public static bool IsUnsupportedBeforeAdd(ProfileItem profile)
        => profile.ConfigType == EConfigType.VLESS
           && AppManager.Instance.GetCoreType(profile, profile.ConfigType) == ECoreType.Xray
           && IsUnsupported(profile);

    private static bool IsUnsupportedNode(ProfileItem profile)
    {
        if (profile.ConfigType is not (EConfigType.VLESS or EConfigType.Trojan)
            || (!profile.StreamSecurity.IsNullOrEmpty() && profile.StreamSecurity != Global.None))
        {
            return false;
        }
        if (profile.ConfigType == EConfigType.VLESS)
        {
            var encryption = profile.GetProtocolExtra().VlessEncryption;
            if (!encryption.IsNullOrEmpty() && encryption != Global.None)
            {
                return false;
            }
        }

        var host = (profile.Address ?? string.Empty).Trim().Trim('[', ']');
        if (host.IsNullOrEmpty() || Utils.IsPrivateNetwork(host))
        {
            return false;
        }
        if (IPAddress.TryParse(host, out _))
        {
            return true;
        }

        var domain = host.TrimEnd('.').ToLowerInvariant();
        return domain.Contains('.')
               && !_privateDomains.Any(it => domain == it || domain.EndsWith("." + it, StringComparison.Ordinal));
    }
}
