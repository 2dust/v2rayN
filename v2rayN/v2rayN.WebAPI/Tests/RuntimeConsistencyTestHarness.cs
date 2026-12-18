using System.Reflection;
using Microsoft.Extensions.Configuration;
using ServiceLib.Handler.Builder;
using ServiceLib.Helper;
using SQLite;
using v2rayN.WebAPI.Contracts;
using v2rayN.WebAPI.Services;

namespace v2rayN.WebAPI.Tests;

internal sealed class RuntimeConsistencyTestHarness : IAsyncDisposable
{
    private static readonly FieldInfo ConfigField =
        typeof(ConfigState).GetField("_current", BindingFlags.Instance | BindingFlags.NonPublic)
        ?? throw new MissingFieldException(typeof(ConfigState).FullName, "_current");

    private readonly string? _previousLocalData;
    private readonly object? _previousConfig;
    private readonly List<SubItem> _existingSubscriptions;
    private readonly List<ProfileItem> _existingProfiles;
    private readonly List<ProfileExItem> _existingProfileExtensions;
    private readonly List<ServerStatItem> _existingServerStats;
    private readonly string _configPath;
    private readonly byte[]? _existingConfigContent;

    public RuntimeConsistencyTestHarness(IConfiguration? configuration = null)
    {
        _previousLocalData = Environment.GetEnvironmentVariable(Global.LocalAppData);
        _previousConfig = ConfigField.GetValue(ConfigState.Instance);
        Environment.SetEnvironmentVariable(Global.LocalAppData, "0");

        Config = CreateConfig();
        ConfigState.Instance.SetCurrent(Config);

        SQLiteHelper.Instance.CreateTable<SubItem>();
        SQLiteHelper.Instance.CreateTable<ProfileItem>();
        SQLiteHelper.Instance.CreateTable<ProfileExItem>();
        SQLiteHelper.Instance.CreateTable<ServerStatItem>();
        _existingSubscriptions = SQLiteHelper.Instance.TableAsync<SubItem>().ToListAsync().GetAwaiter().GetResult();
        _existingProfiles = SQLiteHelper.Instance.TableAsync<ProfileItem>().ToListAsync().GetAwaiter().GetResult();
        _existingProfileExtensions = SQLiteHelper.Instance.TableAsync<ProfileExItem>().ToListAsync().GetAwaiter().GetResult();
        _existingServerStats = SQLiteHelper.Instance.TableAsync<ServerStatItem>().ToListAsync().GetAwaiter().GetResult();
        SQLiteHelper.Instance.DeleteAllAsync<SubItem>().GetAwaiter().GetResult();
        SQLiteHelper.Instance.DeleteAllAsync<ProfileItem>().GetAwaiter().GetResult();
        SQLiteHelper.Instance.DeleteAllAsync<ProfileExItem>().GetAwaiter().GetResult();
        SQLiteHelper.Instance.DeleteAllAsync<ServerStatItem>().GetAwaiter().GetResult();

        _configPath = Utils.GetConfigPath(Global.ConfigFileName);
        _existingConfigContent = File.Exists(_configPath) ? File.ReadAllBytes(_configPath) : null;

        Events = new EventHub();
        Logs = new LogBuffer();
        Operations = new RuntimeOperationCoordinator();
        Runtime = new V2rayRuntime(
            Events,
            Logs,
            configuration ?? new ConfigurationBuilder().Build(),
            null!,
            Operations);
        Core = new FakeCore(Config);
        AttachFakeCore();
    }

    public Config Config { get; }
    public EventHub Events { get; }
    public LogBuffer Logs { get; }
    public RuntimeOperationCoordinator Operations { get; }
    public V2rayRuntime Runtime { get; }
    public FakeCore Core { get; }

    public void AttachFakeCore()
    {
        Runtime.TestHooks = new RuntimeTestHooks
        {
            SuppressCoreMonitor = true,
            BuildPreflight = async profile =>
            {
                if (Core.BeforePreflightAsync is { } beforePreflight)
                {
                    await beforePreflight(profile);
                }
                var failure = Core.PreflightFailure?.Invoke(profile)
                    ?? (Core.PreflightFailForProfileId == profile.IndexId
                        ? OperationView.Fail("profile_validation_failed", ApiMessageKeys.ProfileInvalid)
                        : null);
                return new CoreLaunchPreflightResult(profile, CreateBuiltContext(), failure);
            },
            LaunchCoreProcess = async (profile, cancellationToken) =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                Core.LaunchAttempts++;
                if (Core.BeforeLaunchAsync is { } beforeLaunch)
                {
                    await beforeLaunch(profile, cancellationToken);
                }
                cancellationToken.ThrowIfCancellationRequested();
                Core.Running = true;
                Core.Listening = true;
                Core.Processes.Add(Core.NewIdentity());
                Core.Launches.Add(profile);
            },
            StopCore = async cancellationToken =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                Core.StopCalls++;
                if (Core.BeforeStopAsync is { } beforeStop)
                {
                    await beforeStop(cancellationToken);
                }
                cancellationToken.ThrowIfCancellationRequested();
                Core.Running = false;
                Core.Listening = false;
                Core.Processes.Clear();
            },
            IsListening = (port, _) => Task.FromResult(Core.IsListening(port)),
            ActiveCoreProcesses = () => Core.Processes.ToArray(),
        };
    }

    public async Task<ProfileItem> SeedProfileAsync(
        string indexId,
        string subId = "",
        bool isSub = false,
        string remarks = "node",
        string address = "127.0.0.1",
        int port = 443,
        string password = "secret")
    {
        var profile = new ProfileItem
        {
            IndexId = indexId,
            ConfigType = EConfigType.Trojan,
            CoreType = ECoreType.Xray,
            Remarks = remarks,
            Address = address,
            Port = port,
            Password = password,
            Network = nameof(ETransport.raw),
            StreamSecurity = string.Empty,
            Subid = subId,
            IsSub = isSub,
        };
        await SQLiteHelper.Instance.ReplaceAsync(profile);
        return profile;
    }

    public async Task SeedSubscriptionAsync(
        string id,
        bool enabled = true,
        string url = "http://127.0.0.1/subscription",
        int autoUpdateInterval = 0)
    {
        await SQLiteHelper.Instance.ReplaceAsync(new SubItem
        {
            Id = id,
            Remarks = id,
            SubItemType = ESubItemType.Subscription,
            Url = url,
            Enabled = enabled,
            AutoUpdateInterval = autoUpdateInterval,
        });
    }

    public async Task StartFakeCoreOnAsync(string profileId)
    {
        var result = await Runtime.SelectProfileAsync(profileId, CancellationToken.None);
        if (!result.Success)
        {
            throw new InvalidOperationException($"Could not start fake Core: {result.Code} {result.MessageKey}");
        }
    }

    public Task<OperationView> SelectProfileAsync(string profileId, CancellationToken cancellationToken = default) =>
        Runtime.SelectProfileAsync(profileId, cancellationToken);

    public async Task<bool> RefreshSubscriptionWithAddBatchAsync(
        string subscriptionId,
        string content,
        Func<Func<Task>, CancellationToken, Task> runMutation,
        CancellationToken cancellationToken)
    {
        var count = 0;
        await runMutation(async () =>
        {
            count = await ConfigDbHandler.AddBatchServers(content, subscriptionId, true);
        }, cancellationToken);
        return count > 0;
    }

    public static CoreConfigContextBuilderAllResult CreateBuiltContext() =>
        new(
            new CoreConfigContextBuilderResult(
                new CoreConfigContext
                {
                    Node = new ProfileItem(),
                    RunCoreType = ECoreType.Xray,
                    IsTunEnabled = false,
                },
                NodeValidatorResult.Empty()),
            null);

    private static Config CreateConfig()
    {
        return new Config
        {
            CoreBasicItem = new CoreBasicItem { Loglevel = "warning" },
            TunModeItem = new TunModeItem { EnableTun = false, IcmpRouting = "default" },
            KcpItem = new KcpItem(),
            GrpcItem = new GrpcItem(),
            RoutingBasicItem = new RoutingBasicItem
            {
                DomainStrategy = Global.AsIs,
                DomainStrategy4Singbox = string.Empty,
            },
            GuiItem = new GUIItem { EnableStatistics = false, DisplayRealTimeSpeed = false, EnableLog = false },
            MsgUIItem = new MsgUIItem(),
            UiItem = new UIItem
            {
                CurrentLanguage = "en",
                CurrentFontFamily = "sans",
                MainColumnItem = [],
                WindowSizeItem = [],
            },
            ConstItem = new(),
            SpeedTestItem = new SpeedTestItem
            {
                SpeedPingTestUrl = Global.SpeedPingTestUrls.First(),
                SpeedTestUrl = Global.SpeedTestUrls.First(),
                SpeedTestTimeout = 10,
                MixedConcurrencyCount = 1,
                IPAPIUrl = string.Empty,
            },
            Mux4RayItem = new Mux4RayItem { Concurrency = 8, XudpConcurrency = 16, XudpProxyUDP443 = "reject" },
            Mux4SboxItem = new Mux4SboxItem { Protocol = Global.SingboxMuxs.First(), MaxConnections = 8 },
            HysteriaItem = new HysteriaItem { UpMbps = 100, DownMbps = 100 },
            ClashUIItem = new ClashUIItem { ConnectionsColumnItem = [] },
            SystemProxyItem = new SystemProxyItem
            {
                SystemProxyExceptions = string.Empty,
                SystemProxyAdvancedProtocol = string.Empty,
            },
            WebDavItem = new WebDavItem(),
            CheckUpdateItem = new CheckUpdateItem(),
            Fragment4RayItem = new Fragment4RayItem { Packets = "tlshello", Lengths = ["100-200"], Delays = ["10-20"] },
            Inbound =
            [
                new InItem
                {
                    Protocol = nameof(EInboundProtocol.socks),
                    LocalPort = 18080,
                    UdpEnabled = true,
                    SniffingEnabled = true,
                    RouteOnly = false,
                    DestOverride = ["http", "tls"],
                },
            ],
            GlobalHotkeys = [],
            CoreTypeItem =
            [
                new CoreTypeItem { ConfigType = EConfigType.Trojan, CoreType = ECoreType.Xray },
            ],
            SimpleDNSItem = new SimpleDNSItem
            {
                BootstrapDNS = Global.DomainPureIPDNSAddress.FirstOrDefault(),
                ServeStale = false,
                ParallelQuery = false,
                Strategy4Freedom = Global.AsIs,
                Strategy4Proxy = Global.AsIs,
                Strategy4ProxyDial = Global.AsIs,
            },
            IndexId = string.Empty,
            SubIndexId = string.Empty,
        };
    }

    public async ValueTask DisposeAsync()
    {
        try
        {
            SQLiteHelper.Instance.DeleteAllAsync<SubItem>().GetAwaiter().GetResult();
            SQLiteHelper.Instance.DeleteAllAsync<ProfileItem>().GetAwaiter().GetResult();
            SQLiteHelper.Instance.DeleteAllAsync<ProfileExItem>().GetAwaiter().GetResult();
            SQLiteHelper.Instance.DeleteAllAsync<ServerStatItem>().GetAwaiter().GetResult();
            if (_existingSubscriptions.Count > 0)
            {
                SQLiteHelper.Instance.InsertAllAsync(_existingSubscriptions).GetAwaiter().GetResult();
            }
            if (_existingProfiles.Count > 0)
            {
                SQLiteHelper.Instance.InsertAllAsync(_existingProfiles).GetAwaiter().GetResult();
            }
            if (_existingProfileExtensions.Count > 0)
            {
                SQLiteHelper.Instance.InsertAllAsync(_existingProfileExtensions).GetAwaiter().GetResult();
            }
            if (_existingServerStats.Count > 0)
            {
                SQLiteHelper.Instance.InsertAllAsync(_existingServerStats).GetAwaiter().GetResult();
            }
        }
        finally
        {
            if (_existingConfigContent is not null)
            {
                await File.WriteAllBytesAsync(_configPath, _existingConfigContent);
            }
            else
            {
                File.Delete(_configPath);
            }
            ConfigField.SetValue(ConfigState.Instance, _previousConfig);
            Environment.SetEnvironmentVariable(Global.LocalAppData, _previousLocalData);
        }
    }

    internal sealed class FakeCore(Config config)
    {
        private int _nextProcessId = 41000;

        public bool Running { get; set; }
        public bool Listening { get; set; } = true;
        public List<CoreProcessIdentity> Processes { get; } = [];
        public List<ProfileItem> Launches { get; } = [];
        public int LaunchAttempts { get; set; }
        public int StopCalls { get; set; }
        public string? PreflightFailForProfileId { get; set; }
        public Func<ProfileItem, OperationView?>? PreflightFailure { get; set; }
        public Func<ProfileItem, Task>? BeforePreflightAsync { get; set; }
        public Func<ProfileItem, CancellationToken, Task>? BeforeLaunchAsync { get; set; }
        public Func<CancellationToken, Task>? BeforeStopAsync { get; set; }

        public CoreProcessIdentity NewIdentity() =>
            new(Interlocked.Increment(ref _nextProcessId), "fake-core", 0, "/fake/core");

        public bool IsListening(int port) =>
            Running && Listening && port == config.Inbound.FirstOrDefault()?.LocalPort;

        public void ResetCounters()
        {
            Launches.Clear();
            LaunchAttempts = 0;
            StopCalls = 0;
        }
    }
}
