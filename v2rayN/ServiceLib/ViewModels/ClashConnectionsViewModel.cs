namespace ServiceLib.ViewModels;

public partial class ClashConnectionsViewModel : MyReactiveObject
{
    private const int _closedConnectionTtlSeconds = 3;

    private readonly Dictionary<string, DateTime> _closedConnectionExpireAt = new();
    private readonly HashSet<string> _manuallyClosedIds = [];

    public ClashConnectionsViewModel()
    {
        _config = ConfigTextHandler.Config;
        AutoRefresh = _config.ClashUIItem.ConnectionsAutoRefresh;

        var canEditRemove = this.WhenAnyValue(
            x => x.SelectedSource,
            selectedSource => selectedSource != null && !selectedSource.IsClosed && selectedSource.Id.IsNotEmpty());

        this.WhenAnyValue(
                x => x.AutoRefresh)
            .Subscribe(_ => { _config.ClashUIItem.ConnectionsAutoRefresh = AutoRefresh; });
        ConnectionCloseCmd = ReactiveCommand.CreateFromTask(async () =>
        {
            await ClashConnectionClose(false);
        }, canEditRemove);

        ConnectionCloseAllCmd = ReactiveCommand.CreateFromTask(async () =>
        {
            await ClashConnectionClose(true);
        });

        this.WhenActivated(disposables =>
        {
            var cancelDisposable = new CancellationDisposable();
            cancelDisposable.DisposeWith(disposables);
            var token = cancelDisposable.Token;

            RxSchedulers.MainThreadScheduler.Schedule(() => PruneClosedConnections());
            Task.Run(() => GetClashConnectionsTask(token));
        });
    }

    public BulkObservableCollection<ClashConnectionModel> ConnectionItems { get; } = [];

    [Reactive] public partial ClashConnectionModel SelectedSource { get; set; }

    public ReactiveCommand<RxVoid, RxVoid> ConnectionCloseCmd { get; }
    public ReactiveCommand<RxVoid, RxVoid> ConnectionCloseAllCmd { get; }

    [Reactive] public partial string HostFilter { get; set; }

    [Reactive] public partial bool AutoRefresh { get; set; }

    public bool KeepClosedConnections { get; set; }

    private async Task GetClashConnections()
    {
        var ret = await ClashApiManager.Instance.GetConnections();
        if (ret == null)
        {
            return;
        }

        RxSchedulers.MainThreadScheduler.Schedule(() =>
        {
            _ = RefreshConnections(ret?.connections);
        });
    }

    public async Task RefreshConnections(List<ConnectionItem>? connections, DateTime? utcNow = null)
    {
        var dtNow = DateTime.Now;
        var expireNow = utcNow ?? DateTime.UtcNow;
        var hasFilter = HostFilter.IsNotEmpty();

        var dicCurrent = new Dictionary<string, ClashConnectionModel>();
        foreach (var model in ConnectionItems)
        {
            dicCurrent.TryAdd(model.Id ?? string.Empty, model);
        }

        var allApiIds = new HashSet<string>();
        var incomingIds = new HashSet<string>();

        foreach (var item in connections ?? [])
        {
            var id = item.id ?? string.Empty;
            allApiIds.Add(id);

            if (item.metadata == null)
            {
                continue;
            }
            var dest = item.metadata.host.IsNullOrEmpty() ? item.metadata.destinationIP : item.metadata.host;
            var hostSb = new StringBuilder();
            hostSb.Append(dest);
            hostSb.Append($":{item.metadata.destinationPort}");
            if (!string.IsNullOrEmpty(item.metadata.sniffHost) &&
                dest?.Equals(item.metadata.sniffHost, StringComparison.OrdinalIgnoreCase) == false)
            {
                hostSb.Append($" ({item.metadata.sniffHost})");
            }
            var host = hostSb.ToString();
            if (hasFilter && !host.Contains(HostFilter))
            {
                continue;
            }
            if (!incomingIds.Add(id) || _manuallyClosedIds.Contains(id))
            {
                continue;
            }

            dicCurrent.Remove(id, out var model);
            if (model == null)
            {
                model = new ClashConnectionModel { Id = id };
                ConnectionItems.Add(model);
            }
            else if (model.IsClosed)
            {
                model.IsClosed = false;
            }
            _closedConnectionExpireAt.Remove(id);

            var elapsed = dtNow - item.start;
            model.Network = item.metadata.network;
            model.Type = item.metadata.type;
            model.Host = host;
            model.Time = elapsed.TotalSeconds < 0 ? 1 : elapsed.TotalSeconds;
            model.Elapsed = elapsed.ToString(@"hh\:mm\:ss");
            model.Chain = $"{item.rule} , {string.Join("->", item.chains ?? [])}";
            model.ProcessPath = item.metadata.processPath;
        }

        _manuallyClosedIds.RemoveWhere(id => !allApiIds.Contains(id));

        foreach (var kv in dicCurrent)
        {
            var model = kv.Value;
            if (hasFilter || !KeepClosedConnections)
            {
                ConnectionItems.Remove(model);
                _closedConnectionExpireAt.Remove(kv.Key);
                continue;
            }
            if (model.IsClosed)
            {
                if (!_closedConnectionExpireAt.TryGetValue(kv.Key, out var expireAt) || expireNow >= expireAt)
                {
                    ConnectionItems.Remove(model);
                    _closedConnectionExpireAt.Remove(kv.Key);
                }
                continue;
            }
            model.IsClosed = true;
            _closedConnectionExpireAt[kv.Key] = expireNow.AddSeconds(_closedConnectionTtlSeconds);
        }

        await Task.CompletedTask;
    }

    public void PruneClosedConnections(DateTime? utcNow = null)
    {
        if (_closedConnectionExpireAt.Count == 0)
        {
            return;
        }
        var expireNow = utcNow ?? DateTime.UtcNow;
        var keepClosed = KeepClosedConnections;
        var expiredIds = new HashSet<string>();
        foreach (var kv in _closedConnectionExpireAt)
        {
            if (!keepClosed || expireNow >= kv.Value)
            {
                expiredIds.Add(kv.Key);
            }
        }
        if (expiredIds.Count == 0)
        {
            return;
        }
        foreach (var id in expiredIds)
        {
            _closedConnectionExpireAt.Remove(id);
        }
        for (var i = ConnectionItems.Count - 1; i >= 0; i--)
        {
            var model = ConnectionItems[i];
            if (model.IsClosed && expiredIds.Contains(model.Id ?? string.Empty))
            {
                ConnectionItems.RemoveAt(i);
            }
        }
    }

    public async Task ClashConnectionClose(bool all)
    {
        if (all)
        {
            var closedAll = await ClashApiManager.Instance.CloseConnection(string.Empty);
            if (closedAll)
            {
                foreach (var item in ConnectionItems)
                {
                    if (item.Id.IsNotEmpty())
                    {
                        _manuallyClosedIds.Add(item.Id);
                    }
                }
                ConnectionItems.Clear();
                _closedConnectionExpireAt.Clear();
                SelectedSource = null;
            }
            await GetClashConnections();
            return;
        }

        var selected = SelectedSource;
        if (string.IsNullOrEmpty(selected?.Id) || selected.IsClosed)
        {
            return;
        }
        var closed = await ClashApiManager.Instance.CloseConnection(selected.Id);
        if (closed)
        {
            _manuallyClosedIds.Add(selected.Id);
            _closedConnectionExpireAt.Remove(selected.Id);
            ConnectionItems.Remove(selected);
            if (ReferenceEquals(SelectedSource, selected))
            {
                SelectedSource = null;
            }
        }
        await GetClashConnections();
    }

    public async Task GetClashConnectionsTask(CancellationToken token = default)
    {
        try
        {
            var numOfExecuted = 1;
            using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
            while (await timer.WaitForNextTickAsync(token).ConfigureAwait(false))
            {
                numOfExecuted++;
                RxSchedulers.MainThreadScheduler.Schedule(() => PruneClosedConnections());
                if (!(AutoRefresh && AppManager.Instance.ShowInTaskbar &&
                      AppManager.Instance.IsRunningCore(ECoreType.sing_box)))
                {
                    continue;
                }

                if (_config.ClashUIItem.ConnectionsRefreshInterval <= 0)
                {
                    continue;
                }

                if (numOfExecuted % _config.ClashUIItem.ConnectionsRefreshInterval != 0)
                {
                    continue;
                }
                await GetClashConnections();
            }
        }
        catch (OperationCanceledException)
        {
            // Ignored
        }
        catch (Exception ex)
        {
            Logging.SaveLog("GetClashConnectionsTask", ex);
        }
    }
}
