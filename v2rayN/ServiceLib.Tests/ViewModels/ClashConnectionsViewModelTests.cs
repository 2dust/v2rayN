using System.Collections.Specialized;
using ReactiveUI.Builder;
using ServiceLib.Tests.CoreConfig;
using ServiceLib.ViewModels;

namespace ServiceLib.Tests.ViewModels;

[NotInParallel]
public class ClashConnectionsViewModelTests
{
    private static readonly DateTime _t0 = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    static ClashConnectionsViewModelTests()
    {
        RxAppBuilder.CreateReactiveUIBuilder().WithCoreServices().BuildApp();
    }

    [Test]
    public async Task RefreshConnectionsUpdatesExistingItemsInPlaceWithoutCollectionChanges()
    {
        var vm = CreateViewModel();
        await vm.RefreshConnections([CreateConnection("a", "a.example.com"), CreateConnection("b", "b.example.com")], _t0);

        await vm.ConnectionItems.Count.Should().BeEqualTo(2);
        var a = vm.ConnectionItems[0];
        var b = vm.ConnectionItems[1];

        var collectionChanges = 0;
        vm.ConnectionItems.CollectionChanged += (_, _) => collectionChanges++;

        await vm.RefreshConnections([CreateConnection("a", "a2.example.com"), CreateConnection("b", "b.example.com")], _t0.AddSeconds(1));

        await collectionChanges.Should().BeEqualTo(0);
        await ReferenceEquals(vm.ConnectionItems[0], a).Should().BeTrue();
        await ReferenceEquals(vm.ConnectionItems[1], b).Should().BeTrue();
        await a.Host.Should().BeEqualTo("a2.example.com:443");
        await b.Host.Should().BeEqualTo("b.example.com:443");
    }

    [Test]
    public async Task RefreshConnectionsRemovesMissingItemsImmediatelyWhenClosedConnectionsDisabled()
    {
        var vm = CreateViewModel(false);
        await vm.RefreshConnections([CreateConnection("a", "a.example.com"), CreateConnection("b", "b.example.com")], _t0);

        await vm.RefreshConnections([CreateConnection("a", "a.example.com")], _t0.AddSeconds(1));

        await vm.ConnectionItems.Count.Should().BeEqualTo(1);
        await vm.ConnectionItems[0].Id.Should().BeEqualTo("a");
    }

    [Test]
    public async Task RefreshConnectionsMarksMissingItemsClosedAndPrunesAfterTtl()
    {
        var vm = CreateViewModel();
        await vm.RefreshConnections([CreateConnection("a", "a.example.com"), CreateConnection("b", "b.example.com")], _t0);
        var b = vm.ConnectionItems[1];

        var collectionChanges = 0;
        var removedActions = new List<NotifyCollectionChangedAction>();
        vm.ConnectionItems.CollectionChanged += (_, e) =>
        {
            collectionChanges++;
            removedActions.Add(e.Action);
        };
        var propertyChanges = new List<string?>();
        b.PropertyChanged += (_, e) => propertyChanges.Add(e.PropertyName);

        await vm.RefreshConnections([CreateConnection("a", "a.example.com")], _t0.AddSeconds(1));

        await vm.ConnectionItems.Count.Should().BeEqualTo(2);
        await b.IsClosed.Should().BeTrue();
        await collectionChanges.Should().BeEqualTo(0);
        await propertyChanges.Should().Contain(nameof(ClashConnectionModel.IsClosed));

        vm.PruneClosedConnections(_t0.AddSeconds(3));
        await vm.ConnectionItems.Count.Should().BeEqualTo(2);

        vm.PruneClosedConnections(_t0.AddSeconds(4));
        await vm.ConnectionItems.Count.Should().BeEqualTo(1);
        await vm.ConnectionItems[0].Id.Should().BeEqualTo("a");
        await removedActions.Should().Contain(NotifyCollectionChangedAction.Remove);
        await removedActions.Should().NotContain(NotifyCollectionChangedAction.Reset);
    }

    [Test]
    public async Task RefreshConnectionsRemovesExpiredClosedItemWithoutReset()
    {
        var vm = CreateViewModel();
        await vm.RefreshConnections([CreateConnection("a", "a.example.com"), CreateConnection("b", "b.example.com")], _t0);
        await vm.RefreshConnections([CreateConnection("a", "a.example.com")], _t0.AddSeconds(1));

        var collectionChanges = 0;
        var resets = 0;
        vm.ConnectionItems.CollectionChanged += (_, e) =>
        {
            collectionChanges++;
            if (e.Action == NotifyCollectionChangedAction.Reset)
            {
                resets++;
            }
        };

        await vm.RefreshConnections([CreateConnection("a", "a.example.com")], _t0.AddSeconds(4));

        await vm.ConnectionItems.Count.Should().BeEqualTo(1);
        await vm.ConnectionItems[0].Id.Should().BeEqualTo("a");
        await collectionChanges.Should().BeEqualTo(1);
        await resets.Should().BeEqualTo(0);
    }

    [Test]
    public async Task RefreshConnectionsRevivesClosedItemWhenItReappears()
    {
        var vm = CreateViewModel();
        await vm.RefreshConnections([CreateConnection("a", "a.example.com"), CreateConnection("b", "b.example.com")], _t0);
        var b = vm.ConnectionItems[1];

        await vm.RefreshConnections([CreateConnection("a", "a.example.com")], _t0.AddSeconds(1));
        await b.IsClosed.Should().BeTrue();

        await vm.RefreshConnections([CreateConnection("a", "a.example.com"), CreateConnection("b", "b.example.com")], _t0.AddSeconds(2));

        await vm.ConnectionItems.Count.Should().BeEqualTo(2);
        await ReferenceEquals(vm.ConnectionItems[1], b).Should().BeTrue();
        await b.IsClosed.Should().BeFalse();

        vm.PruneClosedConnections(_t0.AddSeconds(10));
        await vm.ConnectionItems.Count.Should().BeEqualTo(2);
    }

    [Test]
    public async Task RefreshConnectionsWithHostFilterDropsMissingItemsWithoutTtl()
    {
        var vm = CreateViewModel();
        await vm.RefreshConnections([CreateConnection("a", "match.example.com"), CreateConnection("b", "other.example.com")], _t0);
        await vm.ConnectionItems.Count.Should().BeEqualTo(2);

        vm.HostFilter = "match";
        await vm.RefreshConnections([CreateConnection("a", "match.example.com"), CreateConnection("b", "other.example.com")], _t0.AddSeconds(1));

        await vm.ConnectionItems.Count.Should().BeEqualTo(1);
        await vm.ConnectionItems[0].Id.Should().BeEqualTo("a");
        await vm.ConnectionItems[0].IsClosed.Should().BeFalse();
    }

    private static ClashConnectionsViewModel CreateViewModel(bool keepClosedConnections = true)
    {
        CoreConfigTestFactory.BindAppManagerConfig(CoreConfigTestFactory.CreateConfig());
        return new ClashConnectionsViewModel
        {
            KeepClosedConnections = keepClosedConnections,
        };
    }

    private static ConnectionItem CreateConnection(string id, string host)
    {
        return new ConnectionItem
        {
            id = id,
            metadata = new MetadataItem
            {
                host = host,
                destinationPort = "443",
                network = "tcp",
                type = "HTTP",
                processPath = "test.exe",
            },
            start = DateTime.Now.AddSeconds(-10),
            rule = "Rule",
            chains = ["node1"],
        };
    }
}
