namespace ServiceLib.Tests.Services;

public class SpeedtestServiceBatchTests
{
    [Test]
    [Arguments(0)]
    [Arguments(1000)]
    public async Task EmptySelection_ShouldReturnNoBatches(int pageSize)
    {
        await GetBatches([], pageSize).Count.Should().BeEqualTo(0);
    }

    [Test]
    [Arguments(0)]
    [Arguments(-1)]
    public async Task NonPositivePageSize_ShouldKeepEveryEligibleProfile(int pageSize)
    {
        var profiles = CreateProfiles();
        var batches = GetBatches(profiles, pageSize);

        await batches.Count.Should().BeEqualTo(profiles.Count);
        await batches.SelectMany(batch => batch).Count().Should().BeEqualTo(profiles.Count);
        foreach (var profile in profiles)
        {
            await batches.SelectMany(batch => batch).Count(item => ReferenceEquals(item, profile)).Should().BeEqualTo(1);
        }
    }

    [Test]
    public async Task NormalBatches_ShouldRespectPageSizeAndKeepCoreTypesSeparate()
    {
        var profiles = CreateProfiles();
        var batches = GetBatches(profiles, 2);

        await batches.Count.Should().BeEqualTo(3);
        await batches.SelectMany(batch => batch).Count().Should().BeEqualTo(profiles.Count);
        foreach (var batch in batches)
        {
            await (batch.Count > 0 && batch.Count <= 2).Should().BeTrue();
            await batch.Select(item => item.CoreType).Distinct().Count().Should().BeEqualTo(1);
        }
    }

    [Test]
    public async Task RealPingBatchFallbackToMixedTest_ShouldRetryOnlyFailedItems()
    {
        var config = new Config
        {
            SpeedTestItem = new SpeedTestItem { MixedConcurrencyCount = 2 },
        };
        var service = new SpeedtestService(config, _ => Task.CompletedTask);
        var passedA = new ServerTestItem { IndexId = "ok-1", CoreType = ECoreType.Xray };
        var passedB = new ServerTestItem { IndexId = "ok-2", CoreType = ECoreType.Xray };
        var failedA = new ServerTestItem { IndexId = "fail-1", CoreType = ECoreType.sing_box };
        var failedB = new ServerTestItem { IndexId = "fail-2", CoreType = ECoreType.sing_box };
        List<ServerTestItem> selected = [passedA, passedB, failedA, failedB];

        List<ServerTestItem>? mixedRetryItems = null;
        Func<List<ServerTestItem>, ConcurrentDictionary<string, byte>, CancellationToken, Task<bool>> runBatch =
            (batch, _, _) => Task.FromResult(batch.All(item => item.CoreType == ECoreType.Xray));
        Func<List<ServerTestItem>, ConcurrentDictionary<string, byte>, int, bool, CancellationToken, Task> runMixed =
            (items, _, _, _, _) =>
            {
                mixedRetryItems = items.ToList();
                return Task.CompletedTask;
            };

        var method = typeof(SpeedtestService).GetMethod("RunRealPingBatchCoreAsync", BindingFlags.Instance | BindingFlags.NonPublic)!;
        await (Task)method.Invoke(service, [selected, new ConcurrentDictionary<string, byte>(), 2, runBatch, runMixed, CancellationToken.None])!;

        await mixedRetryItems.Should().NotBeNull();
        await mixedRetryItems!.Select(item => item.IndexId).SequenceEqual(["fail-1", "fail-2"]).Should().BeTrue();
    }

    private static List<ServerTestItem> CreateProfiles() =>
    [
        new() { CoreType = ECoreType.Xray },
        new() { CoreType = ECoreType.Xray },
        new() { CoreType = ECoreType.Xray },
        new() { CoreType = ECoreType.sing_box },
        new() { CoreType = ECoreType.sing_box }
    ];

    private static List<List<ServerTestItem>> GetBatches(List<ServerTestItem> profiles, int pageSize)
    {
        var service = new SpeedtestService(new Config { SpeedTestItem = new() }, _ => Task.CompletedTask);
        var method = typeof(SpeedtestService).GetMethod("GetTestBatchItem", BindingFlags.Instance | BindingFlags.NonPublic)!;
        return (List<List<ServerTestItem>>)method.Invoke(service, [profiles, pageSize])!;
    }
}
