namespace ServiceLib.ViewModels;

public partial class ClashProxiesViewModel : MyReactiveObject
{
    private const int _delayTimeout = 99999999;
    private ClashItem _clashItem = new();

    public ClashProxiesViewModel()
    {
        _config = ConfigTextHandler.Config;

        ProxiesReloadCmd = ReactiveCommand.CreateFromTask(async () =>
        {
            await ProxiesReload();
        });
        ProxyDelayTestCmd = ReactiveCommand.CreateFromTask(async () =>
        {
            if (!string.IsNullOrEmpty(SelectedDetail?.Name))
            {
                await TestProxyDelay(SelectedDetail.Name);
            }
        });

        GroupProxiesDelayTestCmd = ReactiveCommand.CreateFromTask(async () =>
        {
            await TestGroupProxiesDelay();
        });
        ProxiesSelectActivityCmd = ReactiveCommand.CreateFromTask(async () =>
        {
            await SetActiveProxy();
        });

        AutoRefresh = _config.ClashUIItem.ProxiesAutoRefresh;
        SortingSelected = _config.ClashUIItem.ProxiesSorting;
        RuleModeSelected = nameof(ERuleMode.Rule);

        #region WhenAnyValue && ReactiveCommand

        this.WhenAnyValue(x => x.SelectedGroup)
            .Where(y => y != null && y.Name.IsNotEmpty())
            .Subscribe(_ => RefreshProxyDetails());

        this.WhenAnyValue(x => x.RuleModeSelected)
            .Where(y => !string.IsNullOrEmpty(y))
            .Skip(1)
            .SubscribeAsync(async x => await SetRuleMode(x));

        this.WhenAnyValue(x => x.SortingSelected)
            .Where(y => y >= 0)
            .Subscribe(_ => DoSortingSelected());

        this.WhenAnyValue(x => x.AutoRefresh)
            .Where(y => y)
            .Subscribe(_ => { _config.ClashUIItem.ProxiesAutoRefresh = AutoRefresh; });

        #endregion WhenAnyValue && ReactiveCommand

        this.WhenActivated(disposables =>
        {
            var cancelDisposable = new CancellationDisposable();
            cancelDisposable.DisposeWith(disposables);
            var token = cancelDisposable.Token;

            Task.Run(() => GetClashProxiesTask(token));
        });
    }

    public BulkObservableCollection<ClashProxyModel> ProxyGroups { get; } = [];
    public BulkObservableCollection<ClashProxyModel> ProxyDetails { get; } = [];

    public BulkObservableCollection<string> ClashModes { get; } = new(Enum.GetNames<ERuleMode>().ToList());

    [Reactive] public partial ClashProxyModel? SelectedGroup { get; set; }

    [Reactive] public partial ClashProxyModel? SelectedDetail { get; set; }

    public ReactiveCommand<RxVoid, RxVoid> ProxiesReloadCmd { get; }
    public ReactiveCommand<RxVoid, RxVoid> ProxyDelayTestCmd { get; }
    public ReactiveCommand<RxVoid, RxVoid> GroupProxiesDelayTestCmd { get; }
    public ReactiveCommand<RxVoid, RxVoid> ProxiesSelectActivityCmd { get; }

    [Reactive] public partial string RuleModeSelected { get; set; }

    [Reactive] public partial int SortingSelected { get; set; }

    [Reactive] public partial bool AutoRefresh { get; set; }

    private void DoSortingSelected()
    {
        if (SortingSelected != _config.ClashUIItem.ProxiesSorting)
        {
            _config.ClashUIItem.ProxiesSorting = SortingSelected;
        }

        RefreshProxyDetails();
    }

    public async Task ProxiesReload()
    {
        await GetClashProxies();
        await GetClashModes();
    }

    #region task

    public async Task GetClashProxiesTask(CancellationToken token = default)
    {
        try
        {
            var numOfExecuted = 1;
            using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
            while (await timer.WaitForNextTickAsync(token).ConfigureAwait(false))
            {
                numOfExecuted++;
                if (!(AutoRefresh && AppManager.Instance.ShowInTaskbar &&
                      AppManager.Instance.IsRunningCore(ECoreType.sing_box)))
                {
                    continue;
                }

                if (_config.ClashUIItem.ProxiesRefreshInterval <= 0)
                {
                    continue;
                }

                if (numOfExecuted % _config.ClashUIItem.ProxiesRefreshInterval != 0)
                {
                    continue;
                }
                await GetClashProxies();
            }
        }
        catch (OperationCanceledException)
        {
            // Ignored
        }
        catch (Exception ex)
        {
            Logging.SaveLog("GetClashProxiesTask", ex);
        }
    }

    #endregion task

    #region proxy function

    private async Task SetRuleMode(string mode)
    {
        await ClashApiManager.Instance.UpdateClashMode(mode);
    }

    private async Task GetClashProxies()
    {
        var ret = await ClashApiManager.Instance.GetProxies();
        if (ret?.IsEmpty() != false)
        {
            return;
        }
        _clashItem = ret;

        RxSchedulers.MainThreadScheduler.Schedule(() => _ = RefreshProxyGroups());
    }

    public async Task RefreshProxyGroups()
    {
        if (_clashItem.IsEmpty())
        {
            return;
        }

        var selectedName = SelectedGroup?.Name;

        var dicCurrentGroups = new Dictionary<string, ClashProxyModel>();
        foreach (var item in ProxyGroups)
        {
            dicCurrentGroups.TryAdd(item.Name, item);
        }

        var lstProxyGroups = new List<ClashProxyModel>();

        var globalName = "GLOBAL";
        foreach (var kv in _clashItem.Proxies)
        {
            if (!Global.allowSelectType.Contains(kv.Value.type?.ToLower()))
            {
                continue;
            }
            if (kv.Key == globalName)
            {
                continue;
            }
            var item = lstProxyGroups.FirstOrDefault(t => t.Name == kv.Key);
            if (item != null && item.Name.IsNotEmpty())
            {
                continue;
            }
            var model = GetOrCreateModel(dicCurrentGroups, kv.Key);
            model.Now = kv.Value.now;
            model.Type = kv.Value.type;
            lstProxyGroups.Add(model);
        }
        if (_clashItem.Proxies.TryGetValue(globalName, out var globalProxy))
        {
            var model = GetOrCreateModel(dicCurrentGroups, globalName);
            model.Now = globalProxy.now;
            model.Type = globalProxy.type;
            lstProxyGroups.Add(model);
        }

        SyncCollection(ProxyGroups, lstProxyGroups);

        var selectedGroup = ProxyGroups.FirstOrDefault(t => t.Name == selectedName) ?? ProxyGroups.FirstOrDefault();
        if (!ReferenceEquals(SelectedGroup, selectedGroup))
        {
            SelectedGroup = selectedGroup;
        }
        else
        {
            RefreshProxyDetails();
        }
        await Task.CompletedTask;
    }

    private void RefreshProxyDetails()
    {
        var name = SelectedGroup?.Name;
        if (name.IsNullOrEmpty())
        {
            return;
        }
        if (_clashItem.IsEmpty())
        {
            return;
        }

        _clashItem.Proxies.TryGetValue(name, out var proxy);
        if (proxy?.all == null)
        {
            return;
        }
        var dicCurrentDetails = new Dictionary<string, ClashProxyModel>();
        foreach (var item in ProxyDetails)
        {
            dicCurrentDetails.TryAdd(item.Name, item);
        }
        var lstDetails = new List<ClashProxyModel>();
        foreach (var item in proxy.all)
        {
            var proxy2 = TryGetProxy(item);
            if (proxy2 == null)
            {
                continue;
            }
            dicCurrentDetails.Remove(item, out var detail);

            var delay = -1;
            var hasData = false;

            if (proxy2.history is { Count: > 0 })
            {
                delay = proxy2.history.Last().delay;
                hasData = true;
            }
            else if (detail != null)
            {
                delay = detail.Delay;
                hasData = true;
            }

            var isValidDelay = delay is > 0 and not _delayTimeout;

            detail ??= new ClashProxyModel { Name = item };
            detail.IsActive = item == proxy.now;
            detail.Type = proxy2.type;
            detail.Delay = isValidDelay ? delay : _delayTimeout;
            detail.DelayName = !hasData ? string.Empty : (isValidDelay ? $"{delay}ms" : "-1");
            lstDetails.Add(detail);
        }
        // sort
        switch (SortingSelected)
        {
            case 0:
                lstDetails = lstDetails.OrderBy(t => t.Delay).ToList();
                break;

            case 1:
                lstDetails = lstDetails.OrderBy(t => t.Name).ToList();
                break;
        }
        SyncCollection(ProxyDetails, lstDetails);
    }

    private static ClashProxyModel GetOrCreateModel(Dictionary<string, ClashProxyModel> dicExisting, string name)
    {
        return dicExisting.Remove(name, out var model) ? model : new ClashProxyModel { Name = name };
    }

    private static void SyncCollection(BulkObservableCollection<ClashProxyModel> collection, List<ClashProxyModel> lstModels)
    {
        if (collection.Count == lstModels.Count)
        {
            var isSame = true;
            for (var i = 0; i < lstModels.Count; i++)
            {
                if (!ReferenceEquals(collection[i], lstModels[i]))
                {
                    isSame = false;
                    break;
                }
            }
            if (isSame)
            {
                return;
            }
        }
        collection.ReplaceRange(lstModels);
    }

    private ClashProxy? TryGetProxy(string? name)
    {
        if (name.IsNullOrEmpty())
        {
            return null;
        }
        _clashItem.Proxies.TryGetValue(name, out var proxy2);
        return proxy2;
    }

    public async Task SetActiveProxy()
    {
        if (SelectedGroup.Name.IsNullOrEmpty())
        {
            return;
        }
        if (SelectedDetail.Name.IsNullOrEmpty())
        {
            return;
        }
        var groupName = SelectedGroup.Name;
        if (groupName.IsNullOrEmpty())
        {
            return;
        }
        var nodeName = SelectedDetail.Name;
        if (nodeName.IsNullOrEmpty())
        {
            return;
        }
        var selectedProxy = TryGetProxy(groupName);
        if (selectedProxy is not { type: "Selector" })
        {
            NoticeManager.Instance.Enqueue(ResUI.OperationFailed);
            return;
        }

        await ClashApiManager.Instance.SetActiveProxy(groupName, nodeName);
        await GetClashProxies();
        NoticeManager.Instance.Enqueue(ResUI.OperationSuccess);
    }

    private async Task GetClashModes()
    {
        var ret = await ClashApiManager.Instance.GetClashModes();
        if (ret is not { Count: > 0 })
        {
            return;
        }
        ClashModes.ReplaceRange(ret);
        var currentMode = await ClashApiManager.Instance.GetClashMode();
        if (currentMode.IsNullOrEmpty())
        {
            return;
        }
        RuleModeSelected = currentMode;
    }

    private async Task TestProxyDelay(string name)
    {
        var result = await ClashApiManager.Instance.TestDelay(name, _clashItem);
        var model = new SpeedTestResult
        {
            IndexId = name,
            Delay = result.ToString(),
        };
        await ProxiesDelayTestResult(model);
    }

    private async Task TestGroupProxiesDelay()
    {
        var groupProxy = TryGetProxy(SelectedGroup.Name);
        if (!Global.allowSelectType.Contains(groupProxy?.type, StringComparer.OrdinalIgnoreCase))
        {
            return;
        }

        var options = new ParallelOptions
        {
            MaxDegreeOfParallelism = 4,
        };
        await Parallel.ForEachAsync(groupProxy?.all ?? [], options, async (name, _) =>
        {
            await TestProxyDelay(name);
        });
    }

    public async Task ProxiesDelayTestResult(SpeedTestResult result)
    {
        var detail = ProxyDetails.FirstOrDefault(it => it.Name == result.IndexId);
        if (detail == null)
        {
            return;
        }
        var isValid = int.TryParse(result.Delay, out var delay) && delay > 0 && delay != _delayTimeout;
        detail.Delay = isValid ? delay : _delayTimeout;
        detail.DelayName = isValid ? $"{delay}ms" : "-1";
        await Task.CompletedTask;
    }

    #endregion proxy function
}
