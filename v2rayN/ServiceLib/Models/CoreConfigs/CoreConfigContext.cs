namespace ServiceLib.Models.CoreConfigs;

public record CoreConfigContext
{
    public required ProfileItem Node { get; init; }
    public required ECoreType RunCoreType { get; init; }
    public RoutingItem? RoutingItem { get; init; }
    public DNSItem? RawDnsItem { get; init; }
    public SimpleDNSItem SimpleDnsItem { get; init; } = new();
    public Dictionary<string, ProfileItem> AllProxiesMap { get; init; } = new();
    public Config AppConfig { get; init; } = new();
    public FullConfigTemplateItem? FullConfigTemplate { get; init; } = new();

    // Per launch only. Check the same prefixes that the Xray generator installed.
    internal List<IPNetwork>? LinuxTunRoutes { get; init; }

    internal HashSet<IPAddress>? LinuxDnsRoutes { get; init; }

    public Dictionary<string, string> CustomOutboundContent { get; init; } = new();

    // Test ServerTestItem Map
    public Dictionary<string, string> ServerTestItemMap { get; init; } = new();

    // TUN Compatibility
    public bool IsTunEnabled { get; init; } = false;
    public HashSet<string> ProtectDomainList { get; init; } = [];
    // Typically, it is the core of the outbound chain
    public HashSet<ECoreType> ProtectCoreTypeList { get; init; } = [];

    public bool IsWindows { get; init; }
    public bool IsMacOS { get; init; }
    public bool IsLinux { get; init; }

    public SemanticVersion CoreVersion { get; init; } = SemanticVersion.Zero;

    // Defaults to true so that a context built without this flag keeps routing IPv6 into the
    // tunnel; only a positive detection of the host having no global IPv6 address turns it off.
    public bool HasGlobalIPv6Address { get; init; } = true;

    internal bool RouteIPv6 => AppConfig.TunModeItem.EnableIPv6Address
        || (HasGlobalIPv6Address && (RunCoreType == ECoreType.Xray || AppConfig.TunModeItem.AutoRoute));

    // IPv6 requires an MTU of at least 1280. Keep invalid imported settings out of both cores.
    internal int TunMtu
    {
        get
        {
            var tun = AppConfig.TunModeItem;
            var minimum = RouteIPv6 ? 1280 : 576;
            return tun.Mtu >= minimum && tun.Mtu <= ushort.MaxValue ? tun.Mtu : Global.TunMtus.First();
        }
    }

    internal bool IsGeneratedTun => IsTunEnabled && Node.ConfigType != EConfigType.Custom
        && !(FullConfigTemplate is { Enabled: true } && FullConfigTemplate.TunConfig.IsNotEmpty());

    internal bool UseAutoRedirect => IsLinux && IsTunEnabled
        && (RunCoreType == ECoreType.mihomo || (RunCoreType == ECoreType.sing_box && IsGeneratedTun))
        && AppConfig.TunModeItem is { AutoRoute: true, StrictRoute: true };

    // Generation Context
    public Dictionary<object, string> CustomOutboundMap { get; init; } = new();
}
