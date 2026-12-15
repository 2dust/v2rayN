namespace v2rayN.Views;

public partial class SubscriptionWorkflowView
{
    public SubscriptionWorkflowView()
    {
        InitializeComponent();

        this.WhenActivated(disposables =>
        {
            this.OneWayBind(ViewModel, vm => vm.Subscriptions, v => v.subscriptionList.ItemsSource).DisposeWith(disposables);
            this.Bind(ViewModel, vm => vm.UseProxy, v => v.chkUseProxy.IsChecked).DisposeWith(disposables);
            this.Bind(ViewModel, vm => vm.AutoTestAfterUpdateSubscription, v => v.chkAutoTest.IsChecked).DisposeWith(disposables);
            this.Bind(ViewModel, vm => vm.AutoRemoveInvalidAfterTest, v => v.chkAutoRemove.IsChecked).DisposeWith(disposables);
            this.Bind(ViewModel, vm => vm.AutoSortAfterTest, v => v.chkAutoSort.IsChecked).DisposeWith(disposables);
            this.OneWayBind(ViewModel, vm => vm.IsBusy, v => v.subscriptionOptions.IsEnabled, busy => !busy).DisposeWith(disposables);
            this.OneWayBind(ViewModel, vm => vm.IsBusy, v => v.subscriptionList.IsEnabled, busy => !busy).DisposeWith(disposables);

            this.BindCommand(ViewModel, vm => vm.RunCmd, v => v.btnRun).DisposeWith(disposables);

            if (ViewModel != null)
            {
                _ = ViewModel.LoadSubscriptionsAsync();
            }
        });
    }
}
