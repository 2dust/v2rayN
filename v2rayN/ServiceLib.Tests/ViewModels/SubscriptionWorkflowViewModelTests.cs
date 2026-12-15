using ReactiveUI.Builder;
using ReactiveUI.Primitives;
using ServiceLib.Tests.CoreConfig;
using ServiceLib.ViewModels;

namespace ServiceLib.Tests.ViewModels;

[NotInParallel]
public class SubscriptionWorkflowViewModelTests
{
    static SubscriptionWorkflowViewModelTests()
    {
        RxAppBuilder.CreateReactiveUIBuilder().WithCoreServices().BuildApp();
    }

    [Test]
    public async Task LoadSubscriptionsLoadsEnabledSubscriptionsAndRestoresOptions()
    {
        var config = CoreConfigTestFactory.CreateConfig();
        CoreConfigTestFactory.BindAppManagerConfig(config);
        TestDatabase.Initialize();
        var database = SQLiteHelper.Instance;
        var prefix = Guid.NewGuid().ToString("N");
        var enabledA = new SubItem
        {
            Id = $"{prefix}-enabled-a",
            Remarks = "Enabled A",
            SubItemType = ESubItemType.Subscription,
            Url = "https://example.test/enabled-a",
            Enabled = true,
            Sort = 1,
        };
        var disabled = new SubItem
        {
            Id = $"{prefix}-disabled",
            Remarks = "Disabled",
            SubItemType = ESubItemType.Subscription,
            Url = "https://example.test/disabled",
            Enabled = false,
            Sort = 2,
        };
        var group = new SubItem
        {
            Id = $"{prefix}-group",
            Remarks = "Group",
            SubItemType = ESubItemType.Group,
            Url = "https://example.test/group",
            Enabled = true,
            Sort = 3,
        };
        var enabledB = new SubItem
        {
            Id = $"{prefix}-enabled-b",
            Remarks = "Enabled B",
            SubItemType = ESubItemType.Subscription,
            Url = "https://example.test/enabled-b",
            Enabled = true,
            Sort = 4,
        };
        var items = new[] { enabledA, disabled, group, enabledB };
        await database.InsertAllAsync(items);
        try
        {
            var vm = CreateViewModel();
            await vm.LoadSubscriptionsAsync();

            var loaded = vm.Subscriptions
                .Where(item => item.Id.StartsWith(prefix, StringComparison.Ordinal))
                .ToList();
            await loaded.Should().HaveCount(2);
            await loaded.Any(item => item.Id == enabledA.Id && item.Remarks == enabledA.Remarks && item.IsSelected).Should().BeTrue();
            await loaded.Any(item => item.Id == enabledB.Id && item.Remarks == enabledB.Remarks && item.IsSelected).Should().BeTrue();
            await vm.Subscriptions.Any(item => item.Id == disabled.Id || item.Id == group.Id).Should().BeFalse();
            await vm.Subscriptions.All(item => item.IsSelected).Should().BeTrue();

            config.SubscriptionWorkflowItem = new SubscriptionWorkflowItem
            {
                SubIds = [enabledA.Id],
                UseProxy = true,
                AutoTestAfterUpdateSubscription = false,
                AutoRemoveInvalidAfterTest = true,
                AutoSortAfterTest = false,
            };

            var restoredVm = CreateViewModel();
            await restoredVm.LoadSubscriptionsAsync();

            await restoredVm.UseProxy.Should().BeTrue();
            await restoredVm.AutoTestAfterUpdateSubscription.Should().BeFalse();
            await restoredVm.AutoRemoveInvalidAfterTest.Should().BeTrue();
            await restoredVm.AutoSortAfterTest.Should().BeFalse();
            var restored = restoredVm.Subscriptions
                .Where(item => item.Id.StartsWith(prefix, StringComparison.Ordinal))
                .ToList();
            await restored.Should().HaveCount(2);
            await restored.Single(item => item.Id == enabledA.Id).IsSelected.Should().BeTrue();
            await restored.Single(item => item.Id == enabledB.Id).IsSelected.Should().BeFalse();
        }
        finally
        {
            foreach (var item in items)
            {
                await database.DeleteAsync(item);
            }
        }
    }

    [Test]
    public async Task LoadSubscriptionsEmitsNoticeWhenNoEnabledSubscriptionsExist()
    {
        var config = CoreConfigTestFactory.CreateConfig();
        CoreConfigTestFactory.BindAppManagerConfig(config);
        TestDatabase.Initialize();
        var database = SQLiteHelper.Instance;
        var disabledItems = new List<SubItem>();
        try
        {
            var existingSubscriptions = await database.TableAsync<SubItem>().ToListAsync();
            foreach (var item in existingSubscriptions.Where(t => t.SubItemType == ESubItemType.Subscription && t.Enabled))
            {
                item.Enabled = false;
                await database.UpdateAsync(item);
                disabledItems.Add(item);
            }

            var vm = CreateViewModel();
            var messages = new List<string>();
            using var collectMessages = AppEvents.SendSnackMsgRequested
                .AsObservable()
                .Subscribe(new ValueObserver<string>(messages.Add));
            await vm.LoadSubscriptionsAsync();

            await vm.Subscriptions.Count.Should().BeEqualTo(0);
            await messages.Should().Contain(ResUI.LvSubscriptionWorkflowNoSubscriptions);
        }
        finally
        {
            foreach (var item in disabledItems)
            {
                item.Enabled = true;
                await database.UpdateAsync(item);
            }
        }
    }

    [Test]
    public async Task RunCommandWithNoneSelectedSavesOptionsAndDoesNotStartWorkflow()
    {
        var config = CoreConfigTestFactory.CreateConfig();
        CoreConfigTestFactory.BindAppManagerConfig(config);
        TestDatabase.Initialize();
        var vm = CreateViewModel();
        vm.Subscriptions.Add(new SubscriptionWorkflowModel
        {
            Id = "subscription-a",
            Remarks = "Subscription A",
            IsSelected = false,
        });
        vm.UseProxy = true;
        vm.AutoTestAfterUpdateSubscription = false;
        vm.AutoRemoveInvalidAfterTest = true;
        vm.AutoSortAfterTest = false;

        var messages = new List<string>();
        using var collectMessages = AppEvents.SendSnackMsgRequested
            .AsObservable()
            .Subscribe(new ValueObserver<string>(messages.Add));
        await vm.RunCmd.Execute().ToTask();

        await config.SubscriptionWorkflowItem.UseProxy.Should().BeTrue();
        await config.SubscriptionWorkflowItem.AutoTestAfterUpdateSubscription.Should().BeFalse();
        await config.SubscriptionWorkflowItem.AutoRemoveInvalidAfterTest.Should().BeTrue();
        await config.SubscriptionWorkflowItem.AutoSortAfterTest.Should().BeFalse();
        await config.SubscriptionWorkflowItem.SubIds.Should().NotBeNull();
        await config.SubscriptionWorkflowItem.SubIds!.Count.Should().BeEqualTo(0);
        await vm.RunningTask.Should().BeNull();
        await vm.IsBusy.Should().BeFalse();
        await messages.Should().Contain(ResUI.LvSubscriptionWorkflowSelectNone);
    }

    [Test]
    public async Task BusyStateDisablesRunCommandAndSkipsLoadingSubscriptions()
    {
        var config = CoreConfigTestFactory.CreateConfig();
        CoreConfigTestFactory.BindAppManagerConfig(config);
        TestDatabase.Initialize();
        var vm = CreateViewModel();
        vm.Subscriptions.Add(new SubscriptionWorkflowModel
        {
            Id = "subscription-existing",
            Remarks = "Existing",
            IsSelected = true,
        });

        var canExecute = true;
        using var trackCanExecute = vm.RunCmd.CanExecute
            .Subscribe(new ValueObserver<bool>(value => canExecute = value));
        vm.IsBusy = true;

        await canExecute.Should().BeFalse();
        await vm.LoadSubscriptionsAsync();
        await vm.Subscriptions.Count.Should().BeEqualTo(1);
        await vm.Subscriptions[0].Id.Should().BeEqualTo("subscription-existing");
        await vm.Subscriptions[0].IsSelected.Should().BeTrue();
        await vm.IsBusy.Should().BeTrue();
    }

    [Test]
    public async Task LoadAndRunInitializeNullSubscriptionWorkflowItem()
    {
        var config = CoreConfigTestFactory.CreateConfig();
        config.SubscriptionWorkflowItem = null!;
        CoreConfigTestFactory.BindAppManagerConfig(config);
        TestDatabase.Initialize();

        var vm = CreateViewModel();
        await vm.LoadSubscriptionsAsync();

        await config.SubscriptionWorkflowItem.Should().NotBeNull();
        await vm.UseProxy.Should().BeTrue();
        await vm.AutoRemoveInvalidAfterTest.Should().BeTrue();

        config.SubscriptionWorkflowItem = null!;
        vm.Subscriptions.Clear();
        vm.UseProxy = false;
        await vm.RunCmd.Execute().ToTask();

        await config.SubscriptionWorkflowItem.Should().NotBeNull();
        await config.SubscriptionWorkflowItem.UseProxy.Should().BeFalse();
        await config.SubscriptionWorkflowItem.SubIds.Should().NotBeNull();
        await config.SubscriptionWorkflowItem.SubIds!.Count.Should().BeEqualTo(0);
    }

    private static SubscriptionWorkflowViewModel CreateViewModel()
    {
        return new SubscriptionWorkflowViewModel(new ProfilesViewModel());
    }

    private sealed class ValueObserver<T>(Action<T> onNext) : IObserver<T>
    {
        public void OnCompleted()
        {
        }

        public void OnError(Exception error)
        {
        }

        public void OnNext(T value)
        {
            onNext(value);
        }
    }
}
