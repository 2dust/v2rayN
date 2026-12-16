using v2rayN.Desktop.Base;

namespace v2rayN.Desktop.Views;

public partial class RoutingRuleDetailsWindow : WindowBase<RoutingRuleDetailsViewModel>
{
    private sealed record ConditionBlock(
        string Name,
        Border Row,
        Control ValueControl,
        Button RemoveButton,
        Func<RulesItem, bool> IsActive)
    {
        public MenuItem? MenuItem { get; set; }
    }

    private readonly List<ConditionBlock> _conditionBlocks;

    public RoutingRuleDetailsWindow()
    {
        InitializeComponent();

        _conditionBlocks =
        [
            new(ResUI.TbRuleFieldDomain, rowDomain, txtDomain, btnRemoveDomain, r => r.Domain is { Count: > 0 }),
            new(ResUI.TbRuleFieldIp, rowIp, txtIP, btnRemoveIp, r => r.Ip is { Count: > 0 }),
            new(ResUI.TbRuleFieldPort, rowPort, txtPort, btnRemovePort, r => r.Port.IsNotEmpty()),
            new(ResUI.TbRuleFieldNetwork, rowNetwork, cmbNetwork, btnRemoveNetwork, r => r.Network.IsNotEmpty()),
            new(ResUI.TbRuleFieldProtocol, rowProtocol, clbProtocol, btnRemoveProtocol, r => r.Protocol is { Count: > 0 }),
            new(ResUI.TbRuleFieldInboundTag, rowInboundTag, clbInboundTag, btnRemoveInboundTag, r => r.InboundTag is { Count: > 0 }),
            new(ResUI.TbRuleFieldProcess, rowProcess, txtProcess, btnRemoveProcess, r => r.Process is { Count: > 0 }),
        ];

        foreach (var block in _conditionBlocks)
        {
            block.RemoveButton.Click += (_, _) => RemoveCondition(block);
        }
        btnAddCondition.Flyout = BuildAddConditionFlyout();

        Loaded += Window_Loaded;
        btnCancel.Click += (_, _) => Close();
        clbProtocol.SelectionChanged += ClbProtocol_SelectionChanged;
        clbInboundTag.SelectionChanged += ClbInboundTag_SelectionChanged;

        cmbOutboundTag.ItemsSource = Global.OutboundTags;
        clbProtocol.ItemsSource = Global.RuleProtocols;
        clbInboundTag.ItemsSource = Global.InboundTags;
        cmbNetwork.ItemsSource = Global.RuleNetworks;
        cmbRuleType.ItemsSource = Utils.GetEnumNames<ERuleType>().AppendEmpty();

        this.WhenActivated(disposables =>
        {
            this.WhenAnyValue(v => v.ViewModel.SelectedSource)
                .KeepNotNull()
                .Subscribe(InitializeData)
                .DisposeWith(disposables);

            this.Bind(ViewModel, vm => vm.OutboundTag, v => v.cmbOutboundTag.Text).DisposeWith(disposables);
            this.Bind(ViewModel, vm => vm.Remarks, v => v.txtRemarks.Text).DisposeWith(disposables);
            this.Bind(ViewModel, vm => vm.Port, v => v.txtPort.Text).DisposeWith(disposables);
            this.Bind(ViewModel, vm => vm.Network, v => v.cmbNetwork.SelectedValue).DisposeWith(disposables);
            this.Bind(ViewModel, vm => vm.Enabled, v => v.togEnabled.IsChecked).DisposeWith(disposables);
            this.Bind(ViewModel, vm => vm.Domain, v => v.txtDomain.Text).DisposeWith(disposables);
            this.Bind(ViewModel, vm => vm.IP, v => v.txtIP.Text).DisposeWith(disposables);
            this.Bind(ViewModel, vm => vm.Process, v => v.txtProcess.Text).DisposeWith(disposables);
            this.Bind(ViewModel, vm => vm.AutoSort, v => v.chkAutoSort.IsChecked).DisposeWith(disposables);
            this.Bind(ViewModel, vm => vm.RuleType, v => v.cmbRuleType.SelectedValue).DisposeWith(disposables);

            this.BindCommand(ViewModel, vm => vm.SelectProfileCmd, v => v.btnSelectProfile).DisposeWith(disposables);
            this.BindCommand(ViewModel, vm => vm.SaveCmd, v => v.btnSave).DisposeWith(disposables);
        });
    }

    private MenuFlyout BuildAddConditionFlyout()
    {
        var flyout = new MenuFlyout();
        foreach (var block in _conditionBlocks)
        {
            var menuItem = new MenuItem { Header = block.Name };
            menuItem.Click += (_, _) => AddCondition(block);
            block.MenuItem = menuItem;
            flyout.Items.Add(menuItem);
        }

        var allItem = new MenuItem { Header = ResUI.TbRuleFieldAll };
        allItem.Click += (_, _) =>
        {
            foreach (var block in _conditionBlocks)
            {
                block.Row.IsVisible = true;
            }
            RefreshLayout();
        };
        flyout.Items.Add(new Separator());
        flyout.Items.Add(allItem);
        return flyout;
    }

    private void InitializeData(RulesItem rulesItem)
    {
        clbProtocol.SelectedItems?.Clear();
        rulesItem.Protocol?.ForEach(it => clbProtocol.SelectedItems?.Add(it));

        clbInboundTag.SelectedItems?.Clear();
        rulesItem.InboundTag?.ForEach(it => clbInboundTag.SelectedItems?.Add(it));

        foreach (var block in _conditionBlocks)
        {
            block.Row.IsVisible = block.IsActive(rulesItem);
        }
        RefreshLayout();
    }

    private void AddCondition(ConditionBlock block)
    {
        block.Row.IsVisible = true;
        RefreshLayout();
        Dispatcher.UIThread.Post(() => block.ValueControl.Focus(), DispatcherPriority.Input);
    }

    private void RemoveCondition(ConditionBlock block)
    {
        switch (block.ValueControl)
        {
            case TextBox textBox:
                textBox.Text = string.Empty;
                break;
            case ComboBox comboBox:
                comboBox.SelectedValue = null;
                break;
            case ListBox listBox:
                listBox.SelectedItems?.Clear();
                break;
        }
        block.Row.IsVisible = false;
        RefreshLayout();
    }

    private void RefreshLayout()
    {
        var visibleCount = _conditionBlocks.Count(block => block.Row.IsVisible);
        foreach (var block in _conditionBlocks)
        {
            block.MenuItem?.IsEnabled = !block.Row.IsVisible;
        }
        pnlEmptyConditions.IsVisible = visibleCount == 0;
        btnAddCondition.IsEnabled = visibleCount < _conditionBlocks.Count;
    }

    private void Window_Loaded(object? sender, RoutedEventArgs e)
    {
        txtRemarks.Focus();
    }

    private void ClbProtocol_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (ViewModel is { } viewModel)
        {
            viewModel.ProtocolItems = clbProtocol.SelectedItems.Cast<string>().ToList();
        }
    }

    private void ClbInboundTag_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (ViewModel is { } viewModel)
        {
            viewModel.InboundTagItems = clbInboundTag.SelectedItems.Cast<string>().ToList();
        }
    }

    private void linkRuleobjectDoc_Click(object? sender, RoutedEventArgs e)
    {
        ProcUtils.ProcessStart("https://xtls.github.io/config/routing.html#ruleobject");
    }
}
