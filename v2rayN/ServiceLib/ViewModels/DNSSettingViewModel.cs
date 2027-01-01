namespace ServiceLib.ViewModels;

public partial class DNSSettingViewModel : MyReactiveObject, ICloseable
{
    private readonly Task _initialization;

    public event EventHandler? RequestClose;

    [Reactive] public partial bool UseSystemHosts { get; set; }
    [Reactive] public partial bool AddCommonHosts { get; set; }
    [Reactive] public partial bool FakeIP { get; set; }
    [Reactive] public partial string FakeIPRange { get; set; }
    [Reactive] public partial bool FakeIPv6 { get; set; }
    [Reactive] public partial string FakeIPv6Range { get; set; }
    [Reactive] public partial bool BlockBindingQuery { get; set; }
    [Reactive] public partial bool BlockAAAAQuery { get; set; }
    [Reactive] public partial string DirectDNS { get; set; }
    [Reactive] public partial string RemoteDNS { get; set; }
    [Reactive] public partial string BootstrapDNS { get; set; }
    [Reactive] public partial string Strategy4Freedom { get; set; }
    [Reactive] public partial string Strategy4Proxy { get; set; }
    [Reactive] public partial string Strategy4ProxyDial { get; set; }
    [Reactive] public partial string Hosts { get; set; }
    [Reactive] public partial string DirectExpectedIPs { get; set; }
    [Reactive] public partial bool ParallelQuery { get; set; }
    [Reactive] public partial bool ServeStale { get; set; }
    [Reactive] public partial bool EnableHappyEyeballs { get; set; }

    [Reactive] public partial bool UseSystemHostsCompatible { get; set; }
    [Reactive] public partial string DomainStrategy4FreedomCompatible { get; set; } = string.Empty;
    [Reactive] public partial string DomainDNSAddressCompatible { get; set; } = string.Empty;
    [Reactive] public partial string NormalDNSCompatible { get; set; } = string.Empty;
    [Reactive] public partial string TunDNSCompatible { get; set; } = string.Empty;

    [Reactive] public partial string DomainStrategy4Freedom2Compatible { get; set; } = string.Empty;
    [Reactive] public partial string DomainDNSAddress2Compatible { get; set; } = string.Empty;
    [Reactive] public partial string NormalDNS2Compatible { get; set; } = string.Empty;
    [Reactive] public partial string TunDNS2Compatible { get; set; } = string.Empty;
    [Reactive] public partial bool RayCustomDNSEnableCompatible { get; set; }
    [Reactive] public partial bool SBCustomDNSEnableCompatible { get; set; }

    [ObservableAsProperty] public partial bool IsSimpleDNSEnabled { get; }
    [ObservableAsProperty] public partial bool IsFakeIPv6Available { get; }

    public ReactiveCommand<RxVoid, RxVoid> SaveCmd { get; }
    public ReactiveCommand<RxVoid, RxVoid> ImportDefConfig4V2rayCompatibleCmd { get; }
    public ReactiveCommand<RxVoid, RxVoid> ImportDefConfig4SingboxCompatibleCmd { get; }

    public DNSSettingViewModel()
    {
        _config = ConfigTextHandler.Config;
        SaveCmd = ReactiveCommand.CreateFromTask(SaveSettingAsync);

        ImportDefConfig4V2rayCompatibleCmd = ReactiveCommand.CreateFromTask(async () =>
        {
            NormalDNSCompatible = EmbedUtils.GetEmbedText(Global.DNSV2rayNormalFileName);
            TunDNSCompatible = EmbedUtils.GetEmbedText(Global.DNSV2rayNormalFileName);
            await Task.CompletedTask;
        });

        ImportDefConfig4SingboxCompatibleCmd = ReactiveCommand.CreateFromTask(async () =>
        {
            NormalDNS2Compatible = EmbedUtils.GetEmbedText(Global.DNSSingboxNormalFileName);
            TunDNS2Compatible = EmbedUtils.GetEmbedText(Global.TunSingboxDNSFileName);
            await Task.CompletedTask;
        });

        _isSimpleDNSEnabledHelper = this.WhenAnyValue(
                x => x.RayCustomDNSEnableCompatible,
                x => x.SBCustomDNSEnableCompatible,
                (a, b) => !(a && b))
            .ToProperty(this, nameof(IsSimpleDNSEnabled));

        _isFakeIPv6AvailableHelper = this.WhenAnyValue(
                x => x.FakeIP,
                x => x.BlockAAAAQuery,
                (fakeIP, blockAAAA) => fakeIP && !blockAAAA)
            .ToProperty(this, nameof(IsFakeIPv6Available));

        _initialization = Init();
    }

    private async Task Init()
    {
        var item = _config.SimpleDNSItem;
        UseSystemHosts = item.UseSystemHosts ?? false;
        AddCommonHosts = item.AddCommonHosts ?? false;
        FakeIP = item.FakeIP ?? false;
        FakeIPRange = item.FakeIPRange ?? string.Empty;
        FakeIPv6 = item.FakeIPv6 ?? false;
        FakeIPv6Range = item.FakeIPv6Range ?? Global.FakeIPv6Ranges.First();
        BlockBindingQuery = item.BlockBindingQuery ?? false;
        BlockAAAAQuery = item.BlockAAAAQuery ?? false;
        DirectDNS = item.DirectDNS ?? string.Empty;
        RemoteDNS = item.RemoteDNS ?? string.Empty;
        BootstrapDNS = item.BootstrapDNS ?? string.Empty;
        Strategy4Freedom = item.Strategy4Freedom ?? string.Empty;
        Strategy4Proxy = item.Strategy4Proxy ?? string.Empty;
        Strategy4ProxyDial = item.Strategy4ProxyDial ?? string.Empty;
        Hosts = item.Hosts ?? string.Empty;
        DirectExpectedIPs = item.DirectExpectedIPs ?? string.Empty;
        ParallelQuery = item.ParallelQuery ?? false;
        ServeStale = item.ServeStale ?? false;
        EnableHappyEyeballs = item.EnableHappyEyeballs ?? false;
        var item1 = await ConfigDbQuery.GetDNSItem(ECoreType.Xray);
        RayCustomDNSEnableCompatible = item1?.Enabled ?? false;
        UseSystemHostsCompatible = item1?.UseSystemHosts ?? false;
        DomainStrategy4FreedomCompatible = item1?.DomainStrategy4Freedom ?? string.Empty;
        DomainDNSAddressCompatible = item1?.DomainDNSAddress ?? string.Empty;
        NormalDNSCompatible = item1?.NormalDNS ?? string.Empty;
        TunDNSCompatible = item1?.TunDNS ?? string.Empty;

        var item2 = await ConfigDbQuery.GetDNSItem(ECoreType.sing_box);
        SBCustomDNSEnableCompatible = item2?.Enabled ?? false;
        DomainStrategy4Freedom2Compatible = item2?.DomainStrategy4Freedom ?? string.Empty;
        DomainDNSAddress2Compatible = item2?.DomainDNSAddress ?? string.Empty;
        NormalDNS2Compatible = item2?.NormalDNS ?? string.Empty;
        TunDNS2Compatible = item2?.TunDNS ?? string.Empty;
    }

    private async Task SaveSettingAsync()
    {
        await _initialization;
        if (!DnsSettingsUtils.IsValidProfile(ECoreType.Xray, RayCustomDNSEnableCompatible,
                DomainDNSAddressCompatible, NormalDNSCompatible, TunDNSCompatible)
            || !DnsSettingsUtils.IsValidProfile(ECoreType.sing_box, SBCustomDNSEnableCompatible,
                DomainDNSAddress2Compatible, NormalDNS2Compatible, TunDNS2Compatible))
        {
            NoticeManager.Instance.Enqueue(ResUI.FillCorrectDNSText);
            return;
        }

        var previous = _config.SimpleDNSItem;
        var simple = JsonUtils.DeepCopy(previous)!;
        simple.UseSystemHosts = UseSystemHosts;
        simple.AddCommonHosts = AddCommonHosts;
        simple.FakeIP = FakeIP;
        simple.FakeIPRange = FakeIPRange;
        simple.FakeIPv6 = FakeIPv6;
        simple.FakeIPv6Range = FakeIPv6Range;
        simple.BlockBindingQuery = BlockBindingQuery;
        simple.BlockAAAAQuery = BlockAAAAQuery;
        simple.DirectDNS = DirectDNS;
        simple.RemoteDNS = RemoteDNS;
        simple.BootstrapDNS = BootstrapDNS;
        simple.Strategy4Freedom = Strategy4Freedom;
        simple.Strategy4Proxy = Strategy4Proxy;
        simple.Strategy4ProxyDial = Strategy4ProxyDial;
        simple.Hosts = Hosts;
        simple.DirectExpectedIPs = DirectExpectedIPs;
        simple.ParallelQuery = ParallelQuery;
        simple.ServeStale = ServeStale;
        simple.EnableHappyEyeballs = EnableHappyEyeballs;
        if (IsSimpleDNSEnabled && !DnsSettingsUtils.IsValidSimple(simple))
        {
            var invalidIPv6 = IsFakeIPv6Available && FakeIPv6
                && !FakeIPUtils.TryParseIPv6Range(FakeIPv6Range, out _, out _);
            NoticeManager.Instance.Enqueue(invalidIPv6 ? ResUI.FillCorrectFakeIPv6Range : ResUI.FillCorrectDNSText);
            return;
        }

        var xray = await ConfigDbQuery.GetDNSItem(ECoreType.Xray);
        var singbox = await ConfigDbQuery.GetDNSItem(ECoreType.sing_box);
        if (xray == null || singbox == null)
        {
            NoticeManager.Instance.Enqueue(ResUI.OperationFailed);
            return;
        }
        var item1 = JsonUtils.DeepCopy(xray)!;
        var item2 = JsonUtils.DeepCopy(singbox)!;
        item1.Enabled = RayCustomDNSEnableCompatible;
        item1.DomainStrategy4Freedom = DomainStrategy4FreedomCompatible;
        item1.DomainDNSAddress = DomainDNSAddressCompatible;
        item1.UseSystemHosts = UseSystemHostsCompatible;
        item1.NormalDNS = NormalDNSCompatible;
        item1.TunDNS = TunDNSCompatible;

        item2.Enabled = SBCustomDNSEnableCompatible;
        item2.DomainStrategy4Freedom = DomainStrategy4Freedom2Compatible;
        item2.DomainDNSAddress = DomainDNSAddress2Compatible;
        item2.NormalDNS = NormalDNS2Compatible;
        item2.TunDNS = TunDNS2Compatible;

        try
        {
            await SQLiteHelper.Instance.ReplaceAllAsync(new[] { item1, item2 });
            _config.SimpleDNSItem = simple;
            if (await ConfigTextHandler.SaveConfig() != 0)
            {
                _config.SimpleDNSItem = previous;
                await SQLiteHelper.Instance.ReplaceAllAsync(new[] { xray, singbox });
                NoticeManager.Instance.Enqueue(ResUI.OperationFailed);
                return;
            }
        }
        catch (Exception ex)
        {
            Logging.SaveLog(nameof(DNSSettingViewModel), ex);
            NoticeManager.Instance.Enqueue(ResUI.OperationFailed);
            return;
        }
        RequestClose?.Invoke(this, EventArgs.Empty);
    }
}
