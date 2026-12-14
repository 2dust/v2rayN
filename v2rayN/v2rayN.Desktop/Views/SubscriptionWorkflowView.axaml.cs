using DialogHostAvalonia;

namespace v2rayN.Desktop.Views;

public partial class SubscriptionWorkflowView : ReactiveUserControl<SubscriptionWorkflowViewModel>
{
    public SubscriptionWorkflowView()
    {
        InitializeComponent();
        btnClose.Click += (_, _) => DialogHost.Close(null);

        this.WhenActivated(disposables =>
        {
            this.OneWayBind(ViewModel, vm => vm.Subscriptions, view => view.subscriptionList.ItemsSource).DisposeWith(disposables);
            this.Bind(ViewModel, vm => vm.UseProxy, view => view.chkUseProxy.IsChecked).DisposeWith(disposables);
            this.Bind(ViewModel, vm => vm.AutoTestAfterUpdateSubscription, view => view.chkAutoTest.IsChecked).DisposeWith(disposables);
            this.Bind(ViewModel, vm => vm.AutoRemoveInvalidAfterTest, view => view.chkAutoRemove.IsChecked).DisposeWith(disposables);
            this.Bind(ViewModel, vm => vm.AutoSortAfterTest, view => view.chkAutoSort.IsChecked).DisposeWith(disposables);
            this.OneWayBind(ViewModel, vm => vm.IsBusy, view => view.subscriptionOptions.IsEnabled, busy => !busy).DisposeWith(disposables);
            this.OneWayBind(ViewModel, vm => vm.IsBusy, view => view.subscriptionList.IsEnabled, busy => !busy).DisposeWith(disposables);

            this.BindCommand(ViewModel, vm => vm.RunCmd, view => view.btnRun).DisposeWith(disposables);

            _ = ViewModel.LoadSubscriptionsAsync();
        });
    }
}
