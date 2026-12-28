using System.Collections.Specialized;
using ReactiveUI.Builder;
using ServiceLib.Tests.CoreConfig;
using ServiceLib.ViewModels;

namespace ServiceLib.Tests.ViewModels;

[NotInParallel]
public class ClashProxiesViewModelTests
{
    static ClashProxiesViewModelTests()
    {
        RxAppBuilder.CreateReactiveUIBuilder().WithCoreServices().BuildApp();
    }

    [Test]
    public async Task RefreshProxyGroupsKeepsItemsAndSelectionWhenDataUnchanged()
    {
        var vm = CreateViewModel();
        SetClashItem(vm, CreateClashItem(delayA: 100, activeName: "A", includeB: true));

        await vm.RefreshProxyGroups();

        await vm.ProxyGroups.Count.Should().BeEqualTo(1);
        await vm.ProxyDetails.Count.Should().BeEqualTo(2);
        var group = vm.ProxyGroups[0];
        var detailA = vm.ProxyDetails[0];
        var detailB = vm.ProxyDetails[1];
        vm.SelectedDetail = detailA;

        var collectionChanges = 0;
        var propertyChanges = 0;
        vm.ProxyGroups.CollectionChanged += (_, _) => collectionChanges++;
        vm.ProxyDetails.CollectionChanged += (_, _) => collectionChanges++;
        foreach (var item in vm.ProxyGroups.Concat(vm.ProxyDetails))
        {
            item.PropertyChanged += (_, _) => propertyChanges++;
        }

        SetClashItem(vm, CreateClashItem(delayA: 100, activeName: "A", includeB: true));
        await vm.RefreshProxyGroups();

        await collectionChanges.Should().BeEqualTo(0);
        await propertyChanges.Should().BeEqualTo(0);
        await ReferenceEquals(vm.ProxyGroups[0], group).Should().BeTrue();
        await ReferenceEquals(vm.ProxyDetails[0], detailA).Should().BeTrue();
        await ReferenceEquals(vm.ProxyDetails[1], detailB).Should().BeTrue();
        await ReferenceEquals(vm.SelectedGroup, group).Should().BeTrue();
        await ReferenceEquals(vm.SelectedDetail, detailA).Should().BeTrue();
    }

    [Test]
    public async Task RefreshProxyGroupsUpdatesExistingItemsInPlace()
    {
        var vm = CreateViewModel();
        SetClashItem(vm, CreateClashItem(delayA: 100, activeName: "A", includeB: true));
        await vm.RefreshProxyGroups();

        var detailA = vm.ProxyDetails.Single(t => t.Name == "A");
        var detailB = vm.ProxyDetails.Single(t => t.Name == "B");

        var resetCount = 0;
        vm.ProxyDetails.CollectionChanged += (_, e) =>
        {
            if (e.Action == NotifyCollectionChangedAction.Reset)
            {
                resetCount++;
            }
        };

        SetClashItem(vm, CreateClashItem(delayA: 50, activeName: "B", includeB: true));
        await vm.RefreshProxyGroups();

        await resetCount.Should().BeEqualTo(0);
        await ReferenceEquals(vm.ProxyDetails.Single(t => t.Name == "A"), detailA).Should().BeTrue();
        await ReferenceEquals(vm.ProxyDetails.Single(t => t.Name == "B"), detailB).Should().BeTrue();
        await detailA.Delay.Should().BeEqualTo(50);
        await detailA.DelayName.Should().BeEqualTo("50ms");
        await detailA.IsActive.Should().BeFalse();
        await detailB.IsActive.Should().BeTrue();
    }

    [Test]
    public async Task RefreshProxyGroupsAddsNewDetailsAndReusesExistingInstances()
    {
        var vm = CreateViewModel();
        SetClashItem(vm, CreateClashItem(delayA: 100, activeName: "A", includeB: false));
        await vm.RefreshProxyGroups();

        await vm.ProxyDetails.Count.Should().BeEqualTo(1);
        var detailA = vm.ProxyDetails[0];

        SetClashItem(vm, CreateClashItem(delayA: 100, activeName: "A", includeB: true));
        await vm.RefreshProxyGroups();

        await vm.ProxyDetails.Count.Should().BeEqualTo(2);
        await ReferenceEquals(vm.ProxyDetails[0], detailA).Should().BeTrue();
        await vm.ProxyDetails[1].Name.Should().BeEqualTo("B");
    }

    private static ClashProxiesViewModel CreateViewModel()
    {
        CoreConfigTestFactory.BindAppManagerConfig(CoreConfigTestFactory.CreateConfig());
        return new ClashProxiesViewModel();
    }

    private static void SetClashItem(ClashProxiesViewModel vm, ClashItem clashItem)
    {
        var field = typeof(ClashProxiesViewModel).GetField("_clashItem", BindingFlags.Instance | BindingFlags.NonPublic)!;
        field.SetValue(vm, clashItem);
    }

    private static ClashItem CreateClashItem(int delayA, string activeName, bool includeB)
    {
        var proxies = new Dictionary<string, ClashProxy>
        {
            ["G1"] = new()
            {
                name = "G1",
                type = "Selector",
                now = activeName,
                all = includeB ? ["A", "B"] : ["A"],
            },
            ["A"] = new()
            {
                name = "A",
                type = "Shadowsocks",
                history = [new ClashProxy.HistoryItem { delay = delayA }],
            },
        };
        if (includeB)
        {
            proxies["B"] = new()
            {
                name = "B",
                type = "Vmess",
                history = [new ClashProxy.HistoryItem { delay = 200 }],
            };
        }
        return new ClashItem { Proxies = proxies };
    }
}
