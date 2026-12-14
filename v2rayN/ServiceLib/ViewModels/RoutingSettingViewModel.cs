namespace ServiceLib.ViewModels;

public partial class RoutingSettingViewModel : MyReactiveObject
{
    public Interaction<string, bool> ShowYesNoInteraction { get; } = new();

    #region Reactive

    public BulkObservableCollection<RoutingItemModel> RoutingItems { get; } = [];

    [Reactive]
    public partial RoutingItemModel SelectedSource { get; set; }

    public IList<RoutingItemModel> SelectedSources { get; set; }

    [Reactive]
    public partial string DomainStrategy { get; set; }

    [Reactive]
    public partial string DomainStrategy4Singbox { get; set; }

    public ReactiveCommand<RxVoid, RxVoid> RoutingAdvancedAddCmd { get; }
    public ReactiveCommand<RxVoid, RxVoid> RoutingAdvancedRemoveCmd { get; }
    public ReactiveCommand<RxVoid, RxVoid> RoutingAdvancedSetDefaultCmd { get; }
    public ReactiveCommand<RxVoid, RxVoid> RoutingAdvancedImportRulesCmd { get; }
    public ReactiveCommand<RxVoid, RxVoid> MoveTopCmd { get; }
    public ReactiveCommand<RxVoid, RxVoid> MoveUpCmd { get; }
    public ReactiveCommand<RxVoid, RxVoid> MoveDownCmd { get; }
    public ReactiveCommand<RxVoid, RxVoid> MoveBottomCmd { get; }

    public bool IsModified { get; set; }

    #endregion Reactive

    public RoutingSettingViewModel()
    {
        _config = ConfigTextHandler.Config;

        var canEditRemove = this.WhenAnyValue(
            x => x.SelectedSource,
            selectedSource => selectedSource != null && !selectedSource.Remarks.IsNullOrEmpty());

        RoutingAdvancedAddCmd = ReactiveCommand.CreateFromTask(async () =>
        {
            await RoutingAdvancedEditAsync(true);
        });
        RoutingAdvancedRemoveCmd = ReactiveCommand.CreateFromTask(async () =>
        {
            await RoutingAdvancedRemoveAsync();
        }, canEditRemove);
        RoutingAdvancedSetDefaultCmd = ReactiveCommand.CreateFromTask(async () =>
        {
            await RoutingAdvancedSetDefault();
        }, canEditRemove);
        RoutingAdvancedImportRulesCmd = ReactiveCommand.CreateFromTask(async () =>
        {
            await RoutingAdvancedImportRules();
        });
        MoveTopCmd = ReactiveCommand.CreateFromTask(async () =>
        {
            await MoveRouting(EMove.Top);
        }, canEditRemove);
        MoveUpCmd = ReactiveCommand.CreateFromTask(async () =>
        {
            await MoveRouting(EMove.Up);
        }, canEditRemove);
        MoveDownCmd = ReactiveCommand.CreateFromTask(async () =>
        {
            await MoveRouting(EMove.Down);
        }, canEditRemove);
        MoveBottomCmd = ReactiveCommand.CreateFromTask(async () =>
        {
            await MoveRouting(EMove.Bottom);
        }, canEditRemove);

        _ = Init();

        // Auto-save DomainStrategy when changed
        this.WhenAnyValue(
            x => x.DomainStrategy,
            x => x.DomainStrategy4Singbox)
            .Skip(1)
            .DistinctUntilChanged()
            .SubscribeAsync(async x =>
            {
                IsModified = true;
                await SaveSettingsAsync();
            });
    }

    private async Task Init()
    {
        SelectedSource = new();

        DomainStrategy = _config.RoutingBasicItem.DomainStrategy;
        DomainStrategy4Singbox = _config.RoutingBasicItem.DomainStrategy4Singbox;

        await ConfigDbHandler.InitBuiltinRouting();
        await RefreshRoutingItems();
    }

    #region Refresh Save

    public async Task RefreshRoutingItems()
    {
        var models = new List<RoutingItemModel>();

        var routings = await ConfigDbQuery.RoutingItems();
        foreach (var item in routings)
        {
            var it = new RoutingItemModel()
            {
                IsActive = item.IsActive,
                RuleNum = item.RuleNum,
                Id = item.Id,
                Remarks = item.Remarks,
                Url = item.Url,
                CustomIcon = item.CustomIcon,
                CustomRulesetPath4Singbox = item.CustomRulesetPath4Singbox,
                Sort = item.Sort,
            };
            models.Add(it);
        }
        RoutingItems.ReplaceRange(models);
    }

    /// <summary>
    /// Save DomainStrategy settings
    /// </summary>
    public async Task SaveSettingsAsync()
    {
        _config.RoutingBasicItem.DomainStrategy = DomainStrategy;
        _config.RoutingBasicItem.DomainStrategy4Singbox = DomainStrategy4Singbox;
        await ConfigTextHandler.SaveConfig();
    }

    #endregion Refresh Save

    public async Task RoutingAdvancedEditAsync(bool blNew)
    {
        RoutingItem item;
        if (blNew)
        {
            item = new()
            {
                Sort = (RoutingItems.Count + 1) * 10,
                RuleVersion = RoutingItem.CurrentRuleVersion,
            };
        }
        else
        {
            item = await ConfigDbQuery.GetRoutingItem(SelectedSource?.Id);
            if (item is null)
            {
                return;
            }
        }
        var routingRuleSettingViewModel = new RoutingRuleSettingViewModel(item);
        if (await AppManager.Instance.WindowDialog.ShowDialogAsync(routingRuleSettingViewModel) == true)
        {
            await RefreshRoutingItems();
            IsModified = true;
        }
    }

    public async Task RoutingAdvancedRemoveAsync()
    {
        if (SelectedSource is null || SelectedSource.Remarks.IsNullOrEmpty())
        {
            NoticeManager.Instance.Enqueue(ResUI.PleaseSelectRules);
            return;
        }
        if (await ShowYesNoInteraction.HandleSafe(ResUI.RemoveServer) == false)
        {
            return;
        }
        foreach (var it in SelectedSources ?? [SelectedSource])
        {
            var item = await ConfigDbQuery.GetRoutingItem(it?.Id);
            if (item != null)
            {
                await ConfigDbHandler.RemoveRoutingItem(item);
            }
        }

        await RefreshRoutingItems();
        IsModified = true;
    }

    public async Task RoutingAdvancedSetDefault()
    {
        var item = await ConfigDbQuery.GetRoutingItem(SelectedSource?.Id);
        if (item is null)
        {
            NoticeManager.Instance.Enqueue(ResUI.PleaseSelectRules);
            return;
        }

        if (await ConfigDbHandler.SetDefaultRouting(item) == 0)
        {
            await RefreshRoutingItems();
            IsModified = true;
        }
    }

    private async Task RoutingAdvancedImportRules()
    {
        if (await ConfigDbHandler.InitRouting(true) == 0)
        {
            await RefreshRoutingItems();
            IsModified = true;
        }
    }

    public async Task MoveRouting(EMove eMove)
    {
        if (SelectedSource is null)
        {
            NoticeManager.Instance.Enqueue(ResUI.PleaseSelectRules);
            return;
        }
        var index = RoutingItems.IndexOf(SelectedSource);
        if (index < 0)
        {
            return;
        }
        var targetIndex = eMove switch
        {
            EMove.Top => 0,
            EMove.Up => index - 1,
            EMove.Down => index + 1,
            EMove.Bottom => RoutingItems.Count - 1,
            _ => index,
        };
        if (targetIndex == index || targetIndex < 0 || targetIndex >= RoutingItems.Count)
        {
            return;
        }
        var item = RoutingItems[index];
        RoutingItems.RemoveAt(index);
        RoutingItems.Insert(targetIndex, item);
        SelectedSource = item;
        await SaveSortAsync();
    }

    /// <summary>
    /// Persist the current row order of RoutingItems as sort values.
    /// </summary>
    public async Task SaveSortAsync()
    {
        IsModified = true;
        try
        {
            for (var i = 0; i < RoutingItems.Count; i++)
            {
                var item = RoutingItems[i];
                var sort = (i + 1) * 10;
                item.Sort = sort;
                if (item.Id.IsNullOrEmpty())
                {
                    continue;
                }
                var entity = await ConfigDbQuery.GetRoutingItem(item.Id);
                if (entity is null)
                {
                    continue;
                }
                entity.Sort = sort;
                await ConfigDbHandler.SaveRoutingItem(entity);
            }
            IsModified = true;
        }
        catch (Exception ex)
        {
            Logging.SaveLog(nameof(RoutingSettingViewModel), ex);
        }
    }
}
