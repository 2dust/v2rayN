using System.Diagnostics;
using Microsoft.Extensions.Configuration;

namespace v2rayN.WebAPI.Tests;

/// <summary>
/// Verifies that the core start listener wait honors
/// V2RAYN_WEB_CORE_START_TIMEOUT_SECONDS while keeping the 3-second default.
/// </summary>
[NotInParallel]
public class CoreStartListenerTimeoutTests
{
    private static IConfiguration ConfigurationWithTimeout(string seconds) =>
        new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["V2RAYN_WEB_CORE_START_TIMEOUT_SECONDS"] = seconds,
            })
            .Build();

    [Test]
    public async Task ConfiguredShortTimeoutGivesUpBeforeTheDefaultThreeSeconds()
    {
        await using var harness = new RuntimeConsistencyTestHarness(ConfigurationWithTimeout("1"));
        var profile = await harness.SeedProfileAsync("listener-timeout-short");
        // The core launches but never opens its listener.
        harness.Runtime.TestHooks!.IsListening = (_, _) => Task.FromResult(false);

        var stopwatch = Stopwatch.StartNew();
        var result = await harness.SelectProfileAsync(profile.IndexId);
        stopwatch.Stop();

        await result.Success.Should().BeFalse();
        await result.Code.Should().BeEqualTo("core_start_failed");
        // The default budget is 3s; a 1s override must give up well before that.
        await (stopwatch.Elapsed < TimeSpan.FromSeconds(2.5)).Should().BeTrue();
    }

    [Test]
    public async Task ConfiguredLongTimeoutWaitsForAListenerSlowerThanTheDefault()
    {
        await using var harness = new RuntimeConsistencyTestHarness(ConfigurationWithTimeout("10"));
        var profile = await harness.SeedProfileAsync("listener-timeout-long");
        var stopwatch = Stopwatch.StartNew();
        // The listener only becomes available after the default 3s budget would expire.
        harness.Runtime.TestHooks!.IsListening = (_, _) =>
            Task.FromResult(stopwatch.Elapsed >= TimeSpan.FromSeconds(4));

        var result = await harness.SelectProfileAsync(profile.IndexId);
        stopwatch.Stop();

        await result.Success.Should().BeTrue();
        await (stopwatch.Elapsed >= TimeSpan.FromSeconds(4)).Should().BeTrue();
    }

    [Test]
    public async Task UnsetTimeoutKeepsTheDefaultThreeSecondBudget()
    {
        await using var harness = new RuntimeConsistencyTestHarness();
        var profile = await harness.SeedProfileAsync("listener-timeout-default");
        harness.Runtime.TestHooks!.IsListening = (_, _) => Task.FromResult(false);

        var stopwatch = Stopwatch.StartNew();
        var result = await harness.SelectProfileAsync(profile.IndexId);
        stopwatch.Stop();

        await result.Success.Should().BeFalse();
        await result.Code.Should().BeEqualTo("core_start_failed");
        await (stopwatch.Elapsed >= TimeSpan.FromSeconds(2.5)).Should().BeTrue();
        await (stopwatch.Elapsed < TimeSpan.FromSeconds(6)).Should().BeTrue();
    }
}
