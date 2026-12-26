namespace ServiceLib.Models.CoreConfigs;

public class V2rayConfig
{
    public Log4Ray log { get; set; }
    public JsonObject? dns { get; set; }
    public JsonNode? fakedns { get; set; }
    public List<Inbounds4Ray> inbounds { get; set; }
    public List<Outbounds4Ray> outbounds { get; set; }
    public Routing4Ray routing { get; set; }
    public Metrics4Ray? metrics { get; set; }
    public Policy4Ray? policy { get; set; }
    public Stats4Ray? stats { get; set; }
    public Observatory4Ray? observatory { get; set; }
    public BurstObservatory4Ray? burstObservatory { get; set; }
    public string? remarks { get; set; }
}

public class Stats4Ray
{ }

public class Metrics4Ray
{
    public string listen { get; set; }
}

public class Policy4Ray
{
    public SystemPolicy4Ray system { get; set; }
}

public class SystemPolicy4Ray
{
    public bool statsOutboundUplink { get; set; }
    public bool statsOutboundDownlink { get; set; }
}

public class Log4Ray
{
    public string? access { get; set; }

    public string? error { get; set; }

    public string? loglevel { get; set; }
}

public class FakeDns4Ray
{
    public string? ipPool { get; set; }
    public long? poolSize { get; set; }
}

public class Inbounds4Ray
{
    public string tag { get; set; }

    public int? port { get; set; }

    public string? listen { get; set; }

    public string protocol { get; set; }

    public Sniffing4Ray sniffing { get; set; }

    public Inboundsettings4Ray settings { get; set; }
}

public class Inboundsettings4Ray
{
    public string? auth { get; set; }

    public bool? udp { get; set; }

    public string? ip { get; set; }

    public string? address { get; set; }

    public string? decryption { get; set; }

    public bool? allowTransparent { get; set; }

    public List<AccountsItem4Ray>? accounts { get; set; }

    public string? name { get; set; }

    public int? MTU { get; set; }

    public List<string>? gateway { get; set; }

    public List<string>? autoSystemRoutingTable { get; set; }

    public string? autoOutboundsInterface { get; set; }

    public List<string>? dns { get; set; }

    public bool? autoSystemDnsToGateway { get; set; }

    public List<string>? autoSystemWfpBlockLeak { get; set; }
}

public class Sniffing4Ray
{
    public bool enabled { get; set; }
    public List<string>? destOverride { get; set; }
    public bool routeOnly { get; set; }
    public bool? metadataOnly { get; set; }
}

public class Outbounds4Ray
{
    public string tag { get; set; }

    public string protocol { get; set; }

    public string? sendThrough { get; set; }

    public string? targetStrategy { get; set; }

    public Outboundsettings4Ray settings { get; set; }

    public StreamSettings4Ray streamSettings { get; set; }
}

public class Outboundsettings4Ray
{
    public Response4Ray? response { get; set; }

    public JsonNode? firewall { get; set; }

    public int? userLevel { get; set; }

    public string? secretKey { get; set; }

    public JsonNode? address { get; set; }

    public int? port { get; set; }

    public string? user { get; set; }

    public string? pass { get; set; }

    public int? level { get; set; }

    public string? email { get; set; }

    public JsonNode? headers { get; set; }

    public List<WireguardPeer4Ray>? peers { get; set; }

    public bool? noKernelTun { get; set; }

    public int? mtu { get; set; }

    public List<int>? reserved { get; set; }

    public int? workers { get; set; }

    public int? version { get; set; }

    public List<string>? remoteDNS { get; set; }

    public string? id { get; set; }

    public int? alterId { get; set; }

    public string? security { get; set; }

    public string? encryption { get; set; }

    public string? flow { get; set; }

    public string? method { get; set; }

    public bool? ota { get; set; }

    public string? password { get; set; }

    public bool? uot { get; set; }

    public Mux4Ray? multiplex { get; set; }
}

public class WireguardPeer4Ray
{
    public string endpoint { get; set; }
    public string publicKey { get; set; }
    public string? preSharedKey { get; set; }
}

public class Mux4Ray
{
    public bool enabled { get; set; }
    public int? maxInnerConns { get; set; }
    public int? xudpMaxInnerConns { get; set; }
    public string? xudpProxyUDP443 { get; set; }
    public int? maxReuseTimes { get; set; }
    public int? xudpMaxReuseTimes { get; set; }
}

public class Response4Ray
{
    public string type { get; set; }
}

public class Dns4Ray
{
    public Dictionary<string, JsonNode>? hosts { get; set; }
    public List<JsonNode> servers { get; set; }
    public bool? serveStale { get; set; }
    public bool? enableParallelQuery { get; set; }
    public bool? disableFallbackIfMatch { get; set; }
    public string? queryStrategy { get; set; }
    public string? tag { get; set; }
}

public class DnsServer4Ray
{
    public string? address { get; set; }
    public int? port { get; set; }
    public List<string>? domains { get; set; }
    public bool? skipFallback { get; set; }
    public List<string>? expectedIPs { get; set; }
    public bool? finalQuery { get; set; }
    public string? tag { get; set; }
}

public class Routing4Ray
{
    public string domainStrategy { get; set; }

    public List<RulesItem4Ray> rules { get; set; }

    public List<BalancersItem4Ray>? balancers { get; set; }
}

public class RulesItem4Ray
{
    public string? port { get; set; }
    public string? network { get; set; }

    public List<string>? inboundTag { get; set; }

    public string? outboundTag { get; set; }

    public string? balancerTag { get; set; }

    public List<string>? ip { get; set; }

    public List<string>? domain { get; set; }

    public List<string>? protocol { get; set; }

    public List<string>? process { get; set; }
}

public class BalancersItem4Ray
{
    public List<string>? selector { get; set; }
    public BalancersStrategy4Ray? strategy { get; set; }
    public string? tag { get; set; }
}

public class BalancersStrategy4Ray
{
    public string? type { get; set; }
    public BalancersStrategySettings4Ray? settings { get; set; }
}

public class BalancersStrategySettings4Ray
{
    public int? expected { get; set; }
    public string? maxRTT { get; set; }
    public double? tolerance { get; set; }
}

public class Observatory4Ray
{
    public List<string>? subjectSelector { get; set; }
    public string? probeUrl { get; set; }
    public string? probeInterval { get; set; }
    public bool? enableConcurrency { get; set; }
}

public class BurstObservatory4Ray
{
    public List<string>? subjectSelector { get; set; }
    public BurstObservatoryPingConfig4Ray? pingConfig { get; set; }
}

public class BurstObservatoryPingConfig4Ray
{
    public string? destination { get; set; }
    public string? connectivity { get; set; }
    public string? interval { get; set; }
    public int? sampling { get; set; }
    public string? timeout { get; set; }
}

public class StreamSettings4Ray
{
    public string network { get; set; }

    public string security { get; set; }

    public TlsSettings4Ray? tlsSettings { get; set; }

    public RawSettings4Ray? rawSettings { get; set; }

    public KcpSettings4Ray? kcpSettings { get; set; }

    public WsSettings4Ray? wsSettings { get; set; }

    public HttpupgradeSettings4Ray? httpupgradeSettings { get; set; }

    public XhttpSettings4Ray? xhttpSettings { get; set; }

    public HttpSettings4Ray? httpSettings { get; set; }

    public QuicSettings4Ray? quicSettings { get; set; }

    public TlsSettings4Ray? realitySettings { get; set; }

    public GrpcSettings4Ray? grpcSettings { get; set; }

    public HysteriaSettings4Ray? hysteriaSettings { get; set; }

    public MasqueSettings4Ray? masqueSettings { get; set; }
    public XdriveSettings4Ray? xdriveSettings { get; set; }

    public JsonObject? finalmask { get; set; }

    public Sockopt4Ray? sockopt { get; set; }
}

public class TlsSettings4Ray
{
    public string? serverName { get; set; }

    public List<string>? alpn { get; set; }

    public string? fingerprint { get; set; }

    public bool? show { get; set; }
    public string? publicKey { get; set; }
    public string? shortId { get; set; }
    public string? spiderX { get; set; }
    public string? mldsa65Verify { get; set; }
    public List<CertificateSettings4Ray>? certificates { get; set; }
    public string? verifyPeerCertByName { get; set; }
    public string? pinnedPeerCertSha256 { get; set; }
    public bool? disableSystemRoot { get; set; }
    public string? echConfigList { get; set; }
    public Sockopt4Ray? echSockopt { get; set; }
}

public class CertificateSettings4Ray
{
    public List<string>? certificate { get; set; }
    public string? usage { get; set; }
}

public class RawSettings4Ray
{
    public Header4Ray header { get; set; }
}

public class Header4Ray
{
    public string type { get; set; }

    public JsonObject request { get; set; }

    public JsonObject response { get; set; }
}

public class KcpSettings4Ray
{
    public int mtu { get; set; }

    public int tti { get; set; }

    public int uplinkCapacity { get; set; }

    public int downlinkCapacity { get; set; }

    public int cwndMultiplier { get; set; }

    public int maxSendingWindow { get; set; }
}

public class WsSettings4Ray
{
    public string? path { get; set; }
    public string? host { get; set; }

    public Headers4Ray headers { get; set; }
}

public class Headers4Ray
{
    [JsonPropertyName("User-Agent")]
    public string UserAgent { get; set; }
}

public class HttpupgradeSettings4Ray
{
    public string? path { get; set; }

    public string? host { get; set; }

    public Headers4Ray headers { get; set; }
}

public class XhttpSettings4Ray
{
    public string? path { get; set; }
    public string? host { get; set; }
    public string? mode { get; set; }
    public JsonObject? extra { get; set; }
}

public class HttpSettings4Ray
{
    public string? path { get; set; }

    public List<string>? host { get; set; }
}

public class QuicSettings4Ray
{
    public string security { get; set; }

    public string key { get; set; }

    public Header4Ray header { get; set; }
}

public class GrpcSettings4Ray
{
    public string? authority { get; set; }
    public string? serviceName { get; set; }
    public bool multiMode { get; set; }
    public int? idle_timeout { get; set; }
    public int? health_check_timeout { get; set; }
    public bool? permit_without_stream { get; set; }
    public int? initial_windows_size { get; set; }
    public string? user_agent { get; set; }
}

public class HysteriaSettings4Ray
{
    public int version { get; set; }
    public string? auth { get; set; }
}

public class MasqueSettings4Ray
{
    public string? path { get; set; }
    public Dictionary<string, string>? headers { get; set; }
    public MasqueWarpSettings4Ray? warp { get; set; }
}

public class MasqueWarpSettings4Ray
{
    public string? privateKey { get; set; }
    public string? publicKey { get; set; }
    public List<string>? address { get; set; }
}

public class XdriveSettings4Ray
{
    public string? service { get; set; }
    public string? remoteFolder { get; set; }
    public List<string>? secrets { get; set; }
    public S3Settings4Ray? s3 { get; set; }
    public int? segmentBytes { get; set; }
    public int? flushIntervalMs { get; set; }
    public int? pollIntervalMs { get; set; }
    public int? maxPollIntervalMs { get; set; }
    public int? eagerWindowMs { get; set; }
    public int? concurrency { get; set; }
}

public class S3Settings4Ray
{
    public string? endpoint { get; set; }
    public string? region { get; set; }
    public string? bucket { get; set; }
    public bool? pathStyle { get; set; }
}

public class Finalmask4Ray
{
    public List<Mask4Ray>? tcp { get; set; }
    public List<Mask4Ray>? udp { get; set; }
    public QuicParams4Ray? quicParams { get; set; }
}

public class Mask4Ray
{
    public string type { get; set; }
    public MaskSettings4Ray? settings { get; set; }
}

public class MaskSettings4Ray
{
    public string? header { get; set; }
    public string? value { get; set; }

    public string? password { get; set; }

    public string? url { get; set; }
    public List<string>? stunServers { get; set; }
    public string? packetSize { get; set; }

    // udphop
    public string? mode { get; set; }

    public string? interval { get; set; }

    // public List<string>? remoteIPs { get; set; }
    public string? remotePorts { get; set; }

    // fragment
    public string? packets { get; set; }

    public string? length { get; set; }
    public string? delay { get; set; }
    public List<string>? lengths { get; set; }
    public List<string>? delays { get; set; }
    public int? maxSplit { get; set; }

    // noise
    public int? reset { get; set; }

    public List<NoiseMask4Ray>? noise { get; set; }
}

public class NoiseMask4Ray
{
    public string? rand { get; set; }
    public string? delay { get; set; }
}

public class QuicParams4Ray
{
    public string? congestion { get; set; }
    public string? brutalUp { get; set; }
    public string? brutalDown { get; set; }
}

public class AccountsItem4Ray
{
    public string user { get; set; }

    public string pass { get; set; }
}

public class Sockopt4Ray
{
    public string? domainStrategy { get; set; }

    public string? dialerProxy { get; set; }

    [JsonPropertyName("interface")]
    public string? Interface { get; set; }

    public HappyEyeballs4Ray? happyEyeballs { get; set; }
}

public class HappyEyeballs4Ray
{
    public int? tryDelayMs { get; set; }
    public bool? prioritizeIPv6 { get; set; }
    public int? interleave { get; set; }
    public int? maxConcurrentTry { get; set; }
}
