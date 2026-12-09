using ReactiveUI.Builder;
using ServiceLib.Tests.CoreConfig;
using ServiceLib.ViewModels;

namespace ServiceLib.Tests.ViewModels;

[NotInParallel]
public class SubEditViewModelTests
{
    static SubEditViewModelTests()
    {
        RxAppBuilder.CreateReactiveUIBuilder().WithCoreServices().BuildApp();
    }

    [Test]
    public async Task EditorDefaultsAndExistingSelectionsUseEnumTypes()
    {
        CoreConfigTestFactory.BindAppManagerConfig(CoreConfigTestFactory.CreateConfig());
        var created = new SubEditViewModel(new SubItem());
        var group = new SubEditViewModel(new SubItem { Id = "group", SubItemType = ESubItemType.Group, Url = "https://example.test/sub" });
        var subscription = new SubEditViewModel(new SubItem { Id = "subscription", SubItemType = ESubItemType.Subscription });

        await created.SubItemType.Should().BeEqualTo(ESubItemType.Subscription);
        await group.SubItemType.Should().BeEqualTo(ESubItemType.Group);
        await subscription.SubItemType.Should().BeEqualTo(ESubItemType.Subscription);
        await created.IsShowSubscription.Should().BeTrue();
        await group.IsShowSubscription.Should().BeFalse();
        await subscription.IsShowSubscription.Should().BeTrue();
        group.SubItemType = ESubItemType.Subscription;
        await group.IsShowSubscription.Should().BeTrue();
        group.SubItemType = ESubItemType.Group;
        await group.IsShowSubscription.Should().BeFalse();
        await Enum.GetValues<ESubItemType>().Length.Should().BeEqualTo(2);
        await ((int)ESubItemType.Group).Should().BeEqualTo(1);
        await ((int)ESubItemType.Subscription).Should().BeEqualTo(2);
    }

    [Test]
    public async Task GroupSavesHiddenSettingsAndSubscriptionValidatesThemAfterSwitching()
    {
        CoreConfigTestFactory.BindAppManagerConfig(CoreConfigTestFactory.CreateConfig());
        TestDatabase.Initialize();
        var item = new SubItem
        {
            Id = Guid.NewGuid().ToString("N"),
            Remarks = "group",
            SubItemType = ESubItemType.Subscription,
            Url = "invalid url",
            RequestHeaders = "[]",
        };
        await SQLiteHelper.Instance.InsertAsync(item);
        try
        {
            var vm = new SubEditViewModel(item) { SubItemType = ESubItemType.Group };
            var save = typeof(SubEditViewModel).GetMethod("SaveSubAsync", BindingFlags.Instance | BindingFlags.NonPublic)!;
            Task SaveAsync() => (Task)save.Invoke(vm, null)!;

            await SaveAsync();
            var saved = await ConfigDbQuery.GetSubItem(item.Id);
            await saved!.SubItemType.Should().BeEqualTo(ESubItemType.Group);
            await saved.Url.Should().BeEqualTo("invalid url");
            await saved.RequestHeaders.Should().BeEqualTo("[]");

            vm.SubItemType = ESubItemType.Subscription;
            await SaveAsync();
            await (await ConfigDbQuery.GetSubItem(item.Id))!.SubItemType.Should().BeEqualTo(ESubItemType.Group);
            vm.SelectedSource.Url = "https://example.test/sub";
            await SaveAsync();
            await (await ConfigDbQuery.GetSubItem(item.Id))!.SubItemType.Should().BeEqualTo(ESubItemType.Group);
            vm.SelectedSource.RequestHeaders = "{}";
            await SaveAsync();
            saved = await ConfigDbQuery.GetSubItem(item.Id);
            await saved!.SubItemType.Should().BeEqualTo(ESubItemType.Subscription);
            await saved.Url.Should().BeEqualTo("https://example.test/sub");
            await saved.RequestHeaders.Should().BeEqualTo("{}");
        }
        finally
        {
            await SQLiteHelper.Instance.DeleteAsync(item);
        }
    }
}
