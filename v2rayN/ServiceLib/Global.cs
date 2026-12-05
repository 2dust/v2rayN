namespace ServiceLib;

public class Global
{
    public const string AppName = "v2rayN";
    public const string GithubUrl = "https://github.com";
    public const string GithubApiUrl = "https://api.github.com/repos";
    public const string GeoUrl = "https://github.com/Loyalsoldier/v2ray-rules-dat/releases/latest/download/{0}.dat";
    public const string SingboxRulesetUrl = @"https://raw.githubusercontent.com/2dust/sing-box-rules/rule-set-{0}/{1}.srs";
    // Security categories (malware/phishing/cryptominers) are not part of the
    // Loyalsoldier or runetfreedom geosite.dat. They ship in a small standalone
    // security.dat from Chocolate4U/Iran-v2ray-rules and are referenced from
    // routing rules as ext:security.dat:<category> (Xray/V2Ray). For sing-box
    // the same categories are translated to geosite-<category>.srs rule-sets.
    public const string SecurityDatUrl = "https://raw.githubusercontent.com/Chocolate4U/Iran-v2ray-rules/release/security.dat";
    public const string SecurityDatFileName = "security.dat";
    public static readonly string[] SecurityGeositeCategories = ["malware", "phishing", "cryptominers"];
    public static string SecurityGeositeDomain(string category) => $"ext:{SecurityDatFileName}:{category}";
    public static bool IsSecurityGeositeCategory(string? category) =>
        category is not null && SecurityGeositeCategories.Contains(category, StringComparer.OrdinalIgnoreCase);
    // TryParse ext:security.dat:<category> -> <category>; also accepts geosite:<category>.
    public static bool TryParseSecurityGeositeCategory(string? domain, out string category)
    {
        category = string.Empty;
        if (string.IsNullOrEmpty(domain))
        {
            return false;
        }
        string? raw = null;
        if (domain.StartsWith("ext:", StringComparison.OrdinalIgnoreCase))
        {
            var parts = domain.Split(':');
            if (parts.Length == 3 && string.Equals(parts[1], SecurityDatFileName, StringComparison.OrdinalIgnoreCase))
            {
                raw = parts[2];
            }
        }
        else if (domain.StartsWith(GeoSitePrefix, StringComparison.OrdinalIgnoreCase))
        {
            raw = domain[GeoSitePrefix.Length..];
        }
        if (raw is null || !IsSecurityGeositeCategory(raw))
        {
            return false;
        }
        category = raw;
        return true;
    }

    public const string PromotionUrl = @"aHR0cHM6Ly85LjIzNDQ1Ni54eXovYWJjLmh0bWw=";
    public const string ConfigFileName = "guiNConfig.json";
    public const string CoreConfigFileName = "config.json";
    public const string CorePreConfigFileName = "configPre.json";
    public const string CoreSpeedtestConfigFileName = "configTest{0}.json";
    public const string ClashMixinConfigFileName = "Mixin.yaml";

    public const string NamespaceSample = "ServiceLib.Sample.";
    public const string V2raySampleClient = NamespaceSample + "SampleClientConfig";
    public const string SingboxSampleClient = NamespaceSample + "SingboxSampleClientConfig";
    public const string V2raySampleHttpRequestFileName = NamespaceSample + "SampleHttpRequest";
    public const string V2raySampleHttpResponseFileName = NamespaceSample + "SampleHttpResponse";
    public const string V2raySampleInbound = NamespaceSample + "SampleInbound";
    public const string V2raySampleOutbound = NamespaceSample + "SampleOutbound";
    public const string V2raySampleTunInbound = NamespaceSample + "SampleTunInbound";
    public const string V2raySampleTunRules = NamespaceSample + "SampleTunRules";
    public const string SingboxSampleOutbound = NamespaceSample + "SingboxSampleOutbound";
    public const string CustomRoutingFileName = NamespaceSample + "custom_routing_";
    public const string TunSingboxDNSFileName = NamespaceSample + "tun_singbox_dns";
    public const string TunSingboxInboundFileName = NamespaceSample + "tun_singbox_inbound";
    public const string TunSingboxRulesFileName = NamespaceSample + "tun_singbox_rules";
    public const string DNSV2rayNormalFileName = NamespaceSample + "dns_v2ray_normal";
    public const string DNSSingboxNormalFileName = NamespaceSample + "dns_singbox_normal";
    public const string ClashMixinYaml = NamespaceSample + "clash_mixin_yaml";
    public const string ClashTunYaml = NamespaceSample + "clash_tun_yaml";
    public const string LinuxAutostartConfig = NamespaceSample + "linux_autostart_config";
    public const string PacFileName = NamespaceSample + "pac";
    public const string ProxySetOSXShellFileName = NamespaceSample + "proxy_set_osx_sh";
    public const string ProxySetLinuxShellFileName = NamespaceSample + "proxy_set_linux_sh";
    public const string KillAsSudoOSXShellFileName = NamespaceSample + "kill_as_sudo_osx_sh";
    public const string KillAsSudoLinuxShellFileName = NamespaceSample + "kill_as_sudo_linux_sh";
    public const string SingboxFakeIPFilterFileName = NamespaceSample + "singbox_fakeip_filter";
    public const string ChromeRootCertFileName = NamespaceSample + "chrome_roots_pem";
    public const string MozillaRootCertFileName = NamespaceSample + "mozilla_roots_pem";
    public const string TaskXmlTemplateFileName = NamespaceSample + "TaskXmlTemplate";

    public const string ChromeRootProvider = "chrome";
    public const string MozillaRootProvider = "mozilla";

    public const string DefaultSecurity = "auto";
    public const string BindInterfaceAuto = "AUTO";
    public const string DefaultNetwork = "raw";
    public const string RawHeaderHttp = "http";
    public const string None = "none";
    public const string RawNetworkAlias = "tcp";
    public const string DefaultXhttpMode = "auto";
    public const string ProxyTag = "proxy";
    public const string DirectTag = "direct";
    public const string BlockTag = "block";
    public const string DnsOutboundTag = "dns";
    public const string DnsTag = "dns-module";
    public const string DirectDnsTag = "direct-dns";
    public const string BalancerTagSuffix = "-balancer";
    public const string StreamSecurity = "tls";
    public const string StreamSecurityReality = "reality";
    public const string Loopback = "127.0.0.1";
    public const string InboundAPIProtocol = "dokodemo-door";
    public const string HttpProtocol = "http://";
    public const string HttpsProtocol = "https://";
    public const string SocksProtocol = "socks://";
    public const string Socks5Protocol = "socks5://";
    public const string InnerUriProtocol = "v2rayn://";
    public const string AsIs = "AsIs";
    public const string IPIfNonMatch = "IPIfNonMatch";
    public const string IPOnDemand = "IPOnDemand";
    public const string GeoSitePrefix = "geosite:";
    public const string GeoIPPrefix = "geoip:";

    public const string UserEMail = "t@t.tt";
    public const string AutoRunRegPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    public const string AutoRunName = "v2rayNAutoRun";
    public const string SystemProxyExceptionsWindows = "localhost;127.*;10.*;172.16.*;172.17.*;172.18.*;172.19.*;172.20.*;172.21.*;172.22.*;172.23.*;172.24.*;172.25.*;172.26.*;172.27.*;172.28.*;172.29.*;172.30.*;172.31.*;192.168.*";
    public const string SystemProxyExceptionsLinux = "localhost,127.0.0.0/8,::1";
    public const string RoutingRuleComma = "<COMMA>";
    public const string GrpcGunMode = "gun";
    public const string GrpcMultiMode = "multi";
    public const int MaxPort = 65536;
    public const int MinFontSize = 8;
    public const int MinFontSizeCount = 13;
    public const string RebootAs = "rebootas";
    public const string AvaAssets = "avares://v2rayN/Assets/";
    public const string LocalAppData = "V2RAYN_LOCAL_APPLICATION_DATA_V2";
    public const string V2RayLocalAsset = "V2RAY_LOCATION_ASSET";
    public const string XrayLocalAsset = "XRAY_LOCATION_ASSET";
    public const string XrayLocalCert = "XRAY_LOCATION_CERT";
    public const int SpeedTestPageSize = 1000;
    public const int SpeedTestConcurrencyCountMin = 10;
    public const string LinuxBash = "/bin/bash";
    public const string StringTrue = "true";
    public const string StringFalse = "false";
    public const int SqliteMaxBatchSize = 10000;
    public static readonly TimeSpan LocalFetch = TimeSpan.FromSeconds(5);
    public static readonly TimeSpan DirectFetch = TimeSpan.FromSeconds(10);
    public static readonly TimeSpan ProxyFetch = TimeSpan.FromSeconds(30);
    public static readonly TimeSpan DirectDownloadConnect = TimeSpan.FromSeconds(5);
    public static readonly TimeSpan ProxyDownloadConnect = TimeSpan.FromSeconds(10);

    public const string SingboxDirectDNSTagPrefix = "direct-dns-";
    public const string SingboxRemoteDNSTagPrefix = "remote-dns-";
    public const string SingboxDirectDNSTag = "direct-dns-1";
    public const string SingboxRemoteDNSTag = "remote-dns-1";
    public const string SingboxDirectDNSTagTemplate = "direct-dns-{0}";
    public const string SingboxRemoteDNSTagTemplate = "remote-dns-{0}";
    public const string SingboxLocalDNSTag = "local-local";
    public const string SingboxHostsDNSTag = "hosts-dns";
    public const string SingboxFakeDNSTag = "fake-dns";
    public const string SingboxSrsDownloadHttpClientTag = "srs-download-http-client";

    public const int Hysteria2DefaultHopInt = 30;
    public const string PolicyGroupExcludeKeywords = @"剩余|过期|到期|重置|[Rr]emaining|[Ee]xpir|[Rr]eset";
    public const string PolicyGroupDefaultAllFilter = $"^(?!.*(?:{PolicyGroupExcludeKeywords})).*$";

    public static readonly List<string> PolicyGroupDefaultFilterList =
    [
        // All nodes (exclude traffic/expiry info)
        PolicyGroupDefaultAllFilter,
        // Low multiplier nodes, e.g. ×0.1, 0.5x, 0.1倍
        @"^.*(?:[×xX✕*]\s*0\.[0-9]+|0\.[0-9]+\s*[×xX✕*倍]).*$",
        // Dedicated line nodes, e.g. IPLC, IEPL
        $@"^(?!.*(?:{PolicyGroupExcludeKeywords})).*(?:专线|IPLC|IEPL|中转).*$",
        // Japan nodes
        $@"^(?!.*(?:{PolicyGroupExcludeKeywords})).*(?:日本|\\b[Jj][Pp]\\b|🇯🇵|[Jj]apan).*$",
    ];

    public static readonly List<string> IEProxyProtocols =
    [
        "{ip}:{http_port}",
        "socks={ip}:{socks_port}",
        "http={ip}:{http_port};https={ip}:{http_port};ftp={ip}:{http_port};socks={ip}:{socks_port}",
        "http=http://{ip}:{http_port};https=http://{ip}:{http_port}",
        ""
    ];

    public static readonly List<string> SubConvertUrls =
    [
        @"https://sub.xeton.dev/sub?url={0}",
        @"https://api.dler.io/sub?url={0}",
        @"http://127.0.0.1:25500/sub?url={0}",
        ""
    ];

    public static readonly List<string> SubConvertConfig =
    [
        @"https://raw.githubusercontent.com/ACL4SSR/ACL4SSR/master/Clash/config/ACL4SSR_Online.ini"
    ];

    public static readonly List<string> SubConvertTargets =
    [
        "",
        "mixed",
        "v2ray",
        "clash",
        "ss"
    ];

    public static readonly List<string> SpeedTestUrls =
    [
        @"https://cachefly.cachefly.net/50mb.test",
        @"https://cachefly.cachefly.net/100mb.test",
        @"https://cachefly.cachefly.net/1mb.test",
        @"https://cachefly.cachefly.net/10mb.test",
        @"https://speed.cloudflare.com/__down?bytes=10000000",
        @"https://speed.cloudflare.com/__down?bytes=50000000",
        @"https://speed.cloudflare.com/__down?bytes=99999999",
    ];

    public static readonly List<string> SpeedPingTestUrls =
    [
        @"https://www.google.com/generate_204",
        @"https://www.youtube.com/generate_204",
        @"https://www.googlevideo.com/generate_204",
        @"https://www.gstatic.com/generate_204",
        @"https://www.apple.com/library/test/success.html",
        @"http://www.msftconnecttest.com/connecttest.txt"
    ];

    public static readonly List<string> GeoFilesSources =
    [
        "",
        @"https://github.com/runetfreedom/russia-v2ray-rules-dat/releases/latest/download/{0}.dat",
        @"https://github.com/Chocolate4U/Iran-v2ray-rules/releases/latest/download/{0}.dat"
    ];

    public static readonly List<string> SingboxRulesetSources =
    [
        "",
        @"https://raw.githubusercontent.com/runetfreedom/russia-v2ray-rules-dat/release/sing-box/rule-set-{0}/{1}.srs",
        @"https://raw.githubusercontent.com/chocolate4u/Iran-sing-box-rules/rule-set/{1}.srs"
    ];

    public static readonly List<string> RoutingRulesSources =
    [
        "",
        @"https://raw.githubusercontent.com/runetfreedom/russia-v2ray-custom-routing-list/main/v2rayN/template.json",
        @"https://raw.githubusercontent.com/Chocolate4U/Iran-v2ray-rules/main/v2rayN/template.json"
    ];

    public static readonly List<string> DNSTemplateSources =
    [
        "",
        @"https://raw.githubusercontent.com/runetfreedom/russia-v2ray-custom-routing-list/main/v2rayN/",
        @"https://raw.githubusercontent.com/Chocolate4U/Iran-v2ray-rules/main/v2rayN/"
    ];

    public const string SecurityBlockRemarks = "Защита: malware/phishing/cryptominers (security.dat)";

    // "Защищённый" variants of the runetfreedom Russia routing profiles are
    // NOT embedded copies: they are generated on the fly by cloning the
    // just-downloaded upstream ruleset and prepending a block rule for
    // ext:security.dat:malware/phishing/cryptominers (see
    // ConfigDbHandler.BuildRussiaSecureRoutingItems). Only the display
    // name is mapped here; the rules themselves always come from upstream.
    // Known upstream profiles get the requested ru-*-защищенный names,
    // any future/unknown profile falls back to "<source>-защищенный".
    public static string GetRussiaSecureRemarks(string? sourceRemarks)
    {
        var remarks = sourceRemarks ?? string.Empty;
        var dashIndex = remarks.IndexOf('-');
        var name = dashIndex >= 0 ? remarks[(dashIndex + 1)..] : remarks;
        return name switch
        {
            "Всё" => "ru-всё-защищенный",
            "Всё, кроме РФ" => "ru-всё, кроме РФ-защищенный",
            "Заблокированное" => "ru-заблокированные-защищенный",
            _ => $"{remarks}-защищенный",
        };
    }

    public static readonly Dictionary<string, string> RawHttpUserAgentTexts = new()
    {
        {"chrome","Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/92.0.4515.131 Safari/537.36" },
        {"firefox","Mozilla/5.0 (Windows NT 10.0; Win64; x64; rv:90.0) Gecko/20100101 Firefox/90.0" },
        {"safari","Mozilla/5.0 (Macintosh; Intel Mac OS X 10_15_7) AppleWebKit/605.1.15 (KHTML, like Gecko) Version/14.1.1 Safari/605.1.15" },
        {"edge","Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/91.0.4472.124 Safari/537.36 Edg/91.0.864.70" },
        {"none",""},
        {"golang","Go-http-client/1.1"},
        {"curl","curl/7.68.0"},
    };

    public const string Hysteria2ProtocolShare = "hy2://";

    public const string Hysteria2RealmProtocolShare = "hysteria2+realm://";

    public const string Hysteria2HttpRealmProtocolShare = "hysteria2+realm+http://";

    public const string NaiveHttpsProtocolShare = "naive+https://";

    public const string NaiveQuicProtocolShare = "naive+quic://";

    public const string SOCKS5Protocol = "socks5://";

    public const string SOCKS4Protocol = "socks4://";

    public static readonly Dictionary<EConfigType, string> ProtocolShares = new()
    {
        { EConfigType.VMess, "vmess://" },
        { EConfigType.Shadowsocks, "ss://" },
        { EConfigType.SOCKS, "socks://" },
        { EConfigType.VLESS, "vless://" },
        { EConfigType.Trojan, "trojan://" },
        { EConfigType.Hysteria2, "hysteria2://" },
        { EConfigType.TUIC, "tuic://" },
        { EConfigType.WireGuard, "wireguard://" },
        { EConfigType.Anytls, "anytls://" },
        { EConfigType.Naive, "naive://" }
    };

    public static readonly Dictionary<EConfigType, string> ProtocolTypes = new()
    {
        { EConfigType.VMess, "vmess" },
        { EConfigType.Shadowsocks, "shadowsocks" },
        { EConfigType.SOCKS, "socks" },
        { EConfigType.HTTP, "http" },
        { EConfigType.VLESS, "vless" },
        { EConfigType.Trojan, "trojan" },
        { EConfigType.Hysteria2, "hysteria2" },
        { EConfigType.TUIC, "tuic" },
        { EConfigType.WireGuard, "wireguard" },
        { EConfigType.Anytls, "anytls" },
        { EConfigType.Naive, "naive" },
        { EConfigType.MASQUE, "masque" },
    };

    public static readonly List<string> VmessSecurities =
    [
        "aes-128-gcm",
        "chacha20-poly1305",
        "auto",
        "none",
        "zero"
    ];

    public static readonly List<string> SsSecurities =
    [
        "aes-256-gcm",
        "aes-128-gcm",
        "chacha20-poly1305",
        "chacha20-ietf-poly1305",
        "none",
        "plain"
    ];

    public static readonly List<string> SsSecuritiesInXray =
    [
        "aes-256-gcm",
        "aes-128-gcm",
        "chacha20-poly1305",
        "chacha20-ietf-poly1305",
        "xchacha20-poly1305",
        "xchacha20-ietf-poly1305",
        "none",
        "plain",
        "2022-blake3-aes-128-gcm",
        "2022-blake3-aes-256-gcm",
        "2022-blake3-chacha20-poly1305"
    ];

    public static readonly List<string> SsSecuritiesInSingbox =
    [
        "aes-256-gcm",
        "aes-192-gcm",
        "aes-128-gcm",
        "chacha20-ietf-poly1305",
        "xchacha20-ietf-poly1305",
        "none",
        "2022-blake3-aes-128-gcm",
        "2022-blake3-aes-256-gcm",
        "2022-blake3-chacha20-poly1305",
        "aes-128-ctr",
        "aes-192-ctr",
        "aes-256-ctr",
        "aes-128-cfb",
        "aes-192-cfb",
        "aes-256-cfb",
        "rc4-md5",
        "chacha20-ietf",
        "xchacha20"
    ];

    public static readonly List<string> Flows =
    [
        "",
        "xtls-rprx-vision",
        "xtls-rprx-vision-udp443"
    ];

    public static readonly List<string> Networks =
    [
        "raw",
        "xhttp",
        "kcp",
        "grpc",
        "ws",
        "httpupgrade",
        "xdrive"
    ];

    public static readonly List<string> KcpHeaderTypes =
    [
        "srtp",
        "utp",
        "wechat-video",
        "dtls",
        "wireguard",
        "dns"
    ];

    public static readonly Dictionary<string, string> KcpHeaderMaskMap = new()
    {
        { "srtp", "srtp" },
        { "utp", "utp" },
        { "wechat-video", "wechat" },
        { "dtls", "dtls" },
        { "wireguard", "wireguard" },
        { "dns", "dns" }
    };

    public static readonly List<string> CoreTypes =
    [
        "Xray",
        "sing_box"
    ];

    public static readonly HashSet<EConfigType> XraySupportConfigType =
    [
        EConfigType.VMess,
        EConfigType.VLESS,
        EConfigType.Shadowsocks,
        EConfigType.Trojan,
        EConfigType.Hysteria2,
        EConfigType.WireGuard,
        EConfigType.MASQUE,
        EConfigType.SOCKS,
        EConfigType.HTTP,
    ];

    public static readonly HashSet<EConfigType> SingboxSupportConfigType =
    [
        EConfigType.VMess,
        EConfigType.VLESS,
        EConfigType.Shadowsocks,
        EConfigType.Trojan,
        EConfigType.Hysteria2,
        EConfigType.TUIC,
        EConfigType.Anytls,
        EConfigType.Naive,
        EConfigType.WireGuard,
        EConfigType.MASQUE,
        EConfigType.SOCKS,
        EConfigType.HTTP,
    ];

    public static readonly HashSet<EConfigType> SingboxOnlyConfigType = SingboxSupportConfigType.Except(XraySupportConfigType).ToHashSet();

    public static readonly List<string> DomainStrategies =
    [
        AsIs,
        IPIfNonMatch,
        IPOnDemand
    ];

    public static readonly List<string> DomainStrategies4Sbox =
    [
        "",
        "prefer_ipv4",
        "prefer_ipv6",
        "ipv4_only",
        "ipv6_only"
    ];

    public static readonly List<string> Fingerprints =
    [
        "chrome",
        "firefox",
        "safari",
        "ios",
        "android",
        "edge",
        "360",
        "qq",
        "random",
        "randomized",
        ""
    ];

    public static readonly List<string> FragmentPacketsOptions =
    [
        "tlshello",
        "1-1",
        "1-2",
        "1-3",
        "1-4",
        "1-5"
    ];

    public static readonly List<string> UserAgent =
    [
        "chrome",
        "firefox",
        "edge",
        "curl",
        "golang",
    ];

    public static readonly List<string> XhttpMode =
    [
        "auto",
        "packet-up",
        "stream-up",
        "stream-one"
    ];

    public static readonly List<string> XdriveServices = ["google-drive", "s3", "local"];

    public static readonly List<string> XdriveProviders =
    [
        "Cloudflare R2",
        "Google Drive",
        "AWS S3 (Global)",
        "Yandex Cloud S3",
        "ArvanCloud S3",
        "Custom S3"
    ];

    public static readonly List<string> DomainStrategy =
    [
        "AsIs",
        "UseIP",
        "UseIPv4v6",
        "UseIPv6v4",
        "UseIPv4",
        "UseIPv6",
        ""
    ];

    public static readonly List<string> DomainDirectDNSAddress =
    [
        "119.29.29.29",
        "223.5.5.5",
        "119.29.29.29,223.5.5.5,https://doh.pub/dns-query",
        "https://doh.pub/dns-query",
        "https://dns.alidns.com/dns-query",
        "https://doh.pub/dns-query,https://dns.alidns.com/dns-query",
        "localhost"
    ];

    public static readonly List<string> DomainRemoteDNSAddress =
    [
        "https://cloudflare-dns.com/dns-query",
        "https://dns.google/dns-query",
        "https://cloudflare-dns.com/dns-query,https://dns.google/dns-query,8.8.8.8",
        "https://dns.cloudflare.com/dns-query",
        "https://doh.dns.sb/dns-query",
        "https://doh.opendns.com/dns-query",
        "https://common.dot.dns.yandex.net/dns-query",
        "https://1.1.1.1/dns-query",
        "https://8.8.8.8/dns-query",
        "https://1.1.1.1/dns-query,https://8.8.8.8/dns-query",
        "8.8.8.8",
        "1.1.1.1",
        "185.222.222.222",
        "208.67.222.222",
        "77.88.8.8"
    ];

    public static readonly List<string> DomainPureIPDNSAddress =
    [
        "119.29.29.29",
        "223.5.5.5",
        "localhost"
    ];

    public static readonly List<string> DomainDNS4PreResolveAddress =
    [
        "",
        "https://doh.pub/dns-query",
        "https://dns.alidns.com/dns-query",
        "119.29.29.29",
        "223.5.5.5",
        "localhost",
        "https://cloudflare-dns.com/dns-query",
        "https://dns.google/dns-query",
        "8.8.8.8",
        "1.1.1.1",
    ];

    public static readonly List<LanguageOption> LanguageOptions =
    [
        new("zh-Hans", "简体中文"),
        new("zh-Hant", "繁體中文"),
        new("en", "English"),
        new("fa", "فارسی"),
        new("fr", "Français"),
        new("ru", "Русский"),
        new("hu", "Magyar"),
        new("id", "Bahasa Indonesia"),
        new("az", "Azərbaycan dili"),
        new("ar", "العربية")
    ];

    public static readonly List<string> Languages =
    [
        .. LanguageOptions.Select(t => t.Value)
    ];

    public static readonly List<string> Alpns =
    [
        "h3",
        "h2",
        "http/1.1",
        "h3,h2",
        "h2,http/1.1",
        "h3,h2,http/1.1",
        ""
    ];

    public static readonly List<string> LogLevels =
    [
        "debug",
        "info",
        "warning",
        "error",
        "none"
    ];

    public static readonly Dictionary<string, string> LogLevelColors = new()
    {
        { "debug",   "#6C757D" },
        { "info",    "#2ECC71" },
        { "warning", "#FFA500" },
        { "error",   "#E74C3C" },
    };

    public static readonly List<string> InboundTags =
    [
        "tun",
        "socks",
        "socks2",
        "socks3",
        "dns-module"
    ];

    public static readonly List<string> RuleProtocols =
    [
        "http",
        "tls",
        "quic",
        "bittorrent"
    ];

    public static readonly List<string> RuleNetworks =
    [
        "",
        "tcp",
        "udp",
        "tcp,udp"
    ];

    public static readonly List<string> destOverrideProtocols =
    [
        "http",
        "tls",
        "quic",
    ];

    public static readonly List<int> TunMtus =
    [
        1280,
        1408,
        1500,
        4064,
        9000,
        65535
    ];

    public static readonly List<string> TunStacks =
    [
        "gvisor",
        "system",
        "mixed"
    ];

    public const string TunDnsModeDefault = "Default";

    public static readonly List<string> TunDnsModes =
    [
        TunDnsModeDefault,
        "disabled",
        "native",
        "hijack"
    ];

    public static readonly List<string> PresetMsgFilters =
    [
        "proxy",
        "direct",
        "block",
        ""
    ];

    public static readonly List<string> SingboxMuxs =
    [
        "h2mux",
        "smux",
        "yamux",
        ""
    ];

    public static readonly List<string> TuicCongestionControls =
    [
        "cubic",
        "new_reno",
        "bbr"
    ];

    public static readonly List<string> NaiveCongestionControls =
    [
        "bbr",
        "bbr2",
        "cubic",
        "reno"
    ];

    public static readonly List<string> allowSelectType =
    [
        "selector",
        "urltest",
        "loadbalance",
        "fallback"
    ];

    public static readonly List<string> notAllowTestType =
    [
        "selector",
        "urltest",
        "direct",
        "reject",
        "compatible",
        "pass",
        "loadbalance",
        "fallback"
    ];

    public static readonly List<string> proxyVehicleType =
    [
        "file",
        "http"
    ];

    public static readonly Dictionary<ECoreType, string> CoreUrls = new()
    {
        { ECoreType.v2fly, "v2fly/v2ray-core" },
        { ECoreType.v2fly_v5, "v2fly/v2ray-core" },
        { ECoreType.Xray, "XTLS/Xray-core" },
        { ECoreType.sing_box, "SagerNet/sing-box" },
        { ECoreType.mihomo, "MetaCubeX/mihomo" },
        { ECoreType.hysteria, "HyNetworks/hysteria" },
        { ECoreType.hysteria2, "HyNetworks/hysteria" },
        { ECoreType.naiveproxy, "klzgrad/naiveproxy" },
        { ECoreType.tuic, "tuic-protocol/tuic" },
        { ECoreType.juicity, "juicity/juicity" },
        { ECoreType.brook, "txthinking/brook" },
        { ECoreType.overtls, "ShadowsocksR-Live/overtls" },
        { ECoreType.shadowquic, "spongebob888/shadowquic" },
        { ECoreType.mieru, "enfein/mieru" },
        { ECoreType.v2rayN, "2dust/v2rayN" },
    };

    public static readonly List<string> OtherGeoUrls =
    [
        @"https://raw.githubusercontent.com/Loyalsoldier/geoip/release/geoip-only-cn-private.dat",
        @"https://raw.githubusercontent.com/Loyalsoldier/geoip/release/Country.mmdb",
        @"https://github.com/MetaCubeX/meta-rules-dat/releases/download/latest/geoip.metadb"
    ];

    public static readonly List<string> IPAPIUrls =
    [
        @"https://api.ip.sb/geoip",
        @"https://api-ipv4.ip.sb/geoip",
        @"https://api-ipv6.ip.sb/geoip",
        @"https://api.ipapi.is",
        @"https://api.internetdata.io/myip",
        @"https://api.ip2location.io/",
        @""
    ];

    public static readonly List<string> UdpTestTargets =
    [
        "ntp:pool.ntp.org",
        "ntp:time.google.com",
        "dns:1.1.1.1",
        "dns:8.8.8.8",
        "dns:dns.google",
        "stun:stun.voztovoice.org",
        "stun:stun.cloudflare.com",
        "stun:stun.l.google.com:19302",
        "mcbe:pms.mc-complex.com",
        "mcbe:bedrock.opblocks.com",
        "mcbe:opsucht.net",
        "mcbe:play.craftersmc.net",
        "mcbe:mps.lemoncloud.net",
        "mcbe:bedrock.talonmc.net",
    ];

    public static readonly List<string> DefaultRealmStunList =
    [
        "turn.cloudflare.com:3478",
        "stun.nextcloud.com:3478",
        "stun.sip.us:3478",
        "global.stun.twilio.com:3478",
    ];

    public static readonly List<string> OutboundTags =
    [
        ProxyTag,
        DirectTag,
        BlockTag
    ];

    public static readonly Dictionary<string, List<string>> PredefinedHosts = new()
    {
        { "dns.google", ["8.8.8.8", "8.8.4.4", "2001:4860:4860::8888", "2001:4860:4860::8844"] },
        { "dns.alidns.com", ["223.5.5.5", "223.6.6.6", "2400:3200::1", "2400:3200:baba::1"] },
        { "one.one.one.one", ["1.1.1.1", "1.0.0.1", "2606:4700:4700::1111", "2606:4700:4700::1001"] },
        { "1dot1dot1dot1.cloudflare-dns.com", ["1.1.1.1", "1.0.0.1", "2606:4700:4700::1111", "2606:4700:4700::1001"] },
        { "cloudflare-dns.com", ["104.16.249.249", "104.16.248.249", "2606:4700::6810:f8f9", "2606:4700::6810:f9f9"] },
        { "dns.cloudflare.com", ["162.159.61.8", "172.64.41.8", "2a06:98c1:52::8", "2803:f800:53::8"] },
        { "dot.pub", ["1.12.12.12", "120.53.53.53"] },
        { "doh.pub", ["1.12.12.12", "120.53.53.53"] },
        { "dns.quad9.net", ["9.9.9.9", "149.112.112.112", "2620:fe::fe", "2620:fe::9"] },
        { "dns.yandex.net", ["77.88.8.8", "77.88.8.1", "2a02:6b8::feed:0ff", "2a02:6b8:0:1::feed:0ff"] },
        { "dns.sb", ["45.11.45.11", "185.222.222.222", "2a09::", "2a11::"] },
        { "dns.umbrella.com", ["208.67.220.220", "208.67.222.222", "2620:119:35::35", "2620:119:53::53"] },
        { "dns.sse.cisco.com", ["208.67.220.220", "208.67.222.222", "2620:119:35::35", "2620:119:53::53"] },
        { "engage.cloudflareclient.com", ["162.159.192.1", "2606:4700:d0::a29f:c001"] }
    };

    public static readonly List<string> ExpectedIPs =
    [
        "geoip:cn",
        "geoip:ir",
        "geoip:ru",
        ""
    ];

    public static readonly List<string> TunIcmpRoutingPolicies =
    [
        "rule",
        "direct",
        "unreachable",
        "drop",
        "reply",
    ];

    public static readonly List<string> FakeIPRanges =
    [
        "198.18.0.0/15",
        "11.0.0.0/8",
    ];

    public static readonly List<string> FakeIPv6Ranges =
    [
        "fc00::/18",
        "2001:2::/48",
    ];

    public static readonly List<string> RootCertProviders =
    [
        "system",
        ChromeRootProvider,
        MozillaRootProvider,
    ];

    public static readonly IReadOnlyList<string> TunIPv4Address =
    [
        "172.18.0.1/30",
        "172.31.0.1/30",
        "172.20.0.1/30",
        "172.16.0.1/30",
        "192.168.100.1/30",
        "10.10.14.1/30",
        "10.1.0.1/30",
        "10.0.0.1/30",
    ];

    // Prefixes must leave room for a peer address (max /126); the sing-box system
    // stack derives a gateway from the first prefix and rejects single-address prefixes.
    public static readonly IReadOnlyList<string> TunIPv6Address =
    [
        "fc00::172:18:0:1/126",
        "fc00::172:31:0:1/126",
        "fc00::172:20:0:1/126",
        "fc00::172:16:0:1/126",
        "fc00::192:168:100:1/126",
        "fc00::10:10:14:1/126",
        "fc00::10:1:0:1/126",
        "fc00::10:0:0:1/126",
    ];
}
