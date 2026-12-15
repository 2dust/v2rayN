namespace ServiceLib.ViewModels;

public partial class SubscriptionWorkflowViewModel : MyReactiveObject
{
    private readonly Config _config;
    private readonly ProfilesViewModel _profilesViewModel;

    public Task? RunningTask { get; private set; }

    public BulkObservableCollection<SubscriptionWorkflowModel> Subscriptions { get; } = [];

    [Reactive] public partial bool UseProxy { get; set; }
    [Reactive] public partial bool AutoTestAfterUpdateSubscription { get; set; } = true;
    [Reactive] public partial bool AutoRemoveInvalidAfterTest { get; set; }
    [Reactive] public partial bool AutoSortAfterTest { get; set; } = true;
    [Reactive] public partial bool IsBusy { get; set; }

    public ReactiveCommand<RxVoid, RxVoid> RunCmd { get; }

    public SubscriptionWorkflowViewModel(ProfilesViewModel profilesViewModel)
    {
        _config = ConfigTextHandler.Config;
        _profilesViewModel = profilesViewModel;

        RunCmd = ReactiveCommand.Create(RunWorkflow, this.WhenAnyValue(x => x.IsBusy, busy => !busy));
    }

    public async Task LoadSubscriptionsAsync()
    {
        if (IsBusy)
        {
            return;
        }

        IsBusy = true;
        try
        {
            var subscriptions = await ConfigDbQuery.SubscriptionSubItems() ?? throw new InvalidOperationException("Could not load subscriptions.");
            var options = _config.SubscriptionWorkflowItem ??= new();
            UseProxy = options.UseProxy;
            AutoTestAfterUpdateSubscription = options.AutoTestAfterUpdateSubscription;
            AutoRemoveInvalidAfterTest = options.AutoRemoveInvalidAfterTest;
            AutoSortAfterTest = options.AutoSortAfterTest;
            var selectedIds = options.SubIds?.ToHashSet();
            var availableSubscriptions = subscriptions
                .Where(item => item.Enabled && item.IsSubscription())
                .Select(item => new SubscriptionWorkflowModel
                {
                    Id = item.Id,
                    Remarks = item.Remarks,
                    IsSelected = selectedIds == null || selectedIds.Contains(item.Id)
                })
                .ToList();
            Subscriptions.ReplaceRange(availableSubscriptions);
            if (Subscriptions.Count == 0)
            {
                NoticeManager.Instance.SendMessageAndEnqueue(ResUI.LvSubscriptionWorkflowNoSubscriptions);
            }
        }
        catch (Exception ex)
        {
            Subscriptions.Clear();
            Logging.SaveLog(nameof(LoadSubscriptionsAsync), ex);
            NoticeManager.Instance.SendMessageAndEnqueue($"Could not load subscriptions: {ex.Message}");
        }
        finally
        {
            IsBusy = false;
        }
    }

    private void SaveOptions()
    {
        var options = _config.SubscriptionWorkflowItem ??= new();
        options.UseProxy = UseProxy;
        options.AutoTestAfterUpdateSubscription = AutoTestAfterUpdateSubscription;
        options.AutoRemoveInvalidAfterTest = AutoRemoveInvalidAfterTest;
        options.AutoSortAfterTest = AutoSortAfterTest;
        options.SubIds = Subscriptions.Where(item => item.IsSelected).Select(item => item.Id).ToList();
    }

    private void RunWorkflow()
    {
        if (IsBusy)
        {
            return;
        }

        SaveOptions();
        var subIds = Subscriptions.Where(item => item.IsSelected).Select(item => item.Id).ToList();
        if (subIds.Count == 0)
        {
            NoticeManager.Instance.SendMessageAndEnqueue(ResUI.LvSubscriptionWorkflowSelectNone);
            return;
        }

        var options = new SubscriptionWorkflowItem
        {
            SubIds = subIds,
            UseProxy = UseProxy,
            AutoTestAfterUpdateSubscription = AutoTestAfterUpdateSubscription,
            AutoRemoveInvalidAfterTest = AutoRemoveInvalidAfterTest,
            AutoSortAfterTest = AutoSortAfterTest,
        };
        IsBusy = true;
        try
        {
            NoticeManager.Instance.SendMessageAndEnqueue(ResUI.LvSubscriptionWorkflowRunTips);
            RunningTask = ExecuteWorkflowAsync(options, _config.IndexId);
        }
        catch (Exception ex)
        {
            Logging.SaveLog(nameof(SubscriptionWorkflowViewModel), ex);
            NoticeManager.Instance.SendMessageAndEnqueue($"Workflow failed: {ex.Message}");
            IsBusy = false;
        }
    }

    private async Task ExecuteWorkflowAsync(SubscriptionWorkflowItem options, string? previousIndexId)
    {
        try
        {
            var handler = new SubscriptionWorkflowHandler(_config, (_, message) =>
            {
                NoticeManager.Instance.SendMessageEx(message);
                return Task.CompletedTask;
            });

            var success = await Task.Run(() => handler.RunAsync(options));
            var resultMessage = ResUI.LvSubscriptionWorkflowCompleted;
            NoticeManager.Instance.SendMessageAndEnqueue(resultMessage);
        }
        catch (Exception ex)
        {
            Logging.SaveLog(nameof(SubscriptionWorkflowViewModel), ex);
            NoticeManager.Instance.SendMessageAndEnqueue($"Workflow failed: {ex.Message}");
        }
        finally
        {
            _profilesViewModel.RefreshServersRequested.Publish();
            if (_config.IndexId != previousIndexId)
            {
                _profilesViewModel.ReloadRequested.Publish();
            }
            IsBusy = false;
        }
    }
}
