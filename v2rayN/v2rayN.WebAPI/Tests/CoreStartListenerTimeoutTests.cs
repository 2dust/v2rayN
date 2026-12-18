using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.Configuration;
using v2rayN.WebAPI.Configuration;
using v2rayN.WebAPI.Services;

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

        var clock = new ListenerClock(harness);
        var result = await harness.SelectProfileAsync(profile.IndexId);

        await result.Success.Should().BeFalse();
        await result.Code.Should().BeEqualTo("core_start_failed");
        // The default budget is 3s; a 1s override must give up well before that.
        await clock.Elapsed.Should().BeEqualTo(TimeSpan.FromSeconds(1));
        await harness.Core.StopCalls.Should().BeEqualTo(1);
        await harness.Core.Processes.Count.Should().BeEqualTo(0);
    }

    [Test]
    public async Task ConfiguredLongTimeoutWaitsForAListenerSlowerThanTheDefault()
    {
        await using var harness = new RuntimeConsistencyTestHarness(ConfigurationWithTimeout("10"));
        var profile = await harness.SeedProfileAsync("listener-timeout-long");
        var clock = new ListenerClock(harness);
        // The listener only becomes available after the default 3s budget would expire.
        harness.Runtime.TestHooks!.IsListening = (_, _) =>
            Task.FromResult(clock.Elapsed >= TimeSpan.FromSeconds(4));

        var result = await harness.SelectProfileAsync(profile.IndexId);

        await result.Success.Should().BeTrue();
        await clock.Elapsed.Should().BeEqualTo(TimeSpan.FromSeconds(4));
    }

    [Test]
    public async Task UnsetTimeoutKeepsTheDefaultThreeSecondBudget()
    {
        await using var harness = new RuntimeConsistencyTestHarness();
        var profile = await harness.SeedProfileAsync("listener-timeout-default");
        harness.Runtime.TestHooks!.IsListening = (_, _) => Task.FromResult(false);

        var clock = new ListenerClock(harness);
        var result = await harness.SelectProfileAsync(profile.IndexId);

        await result.Success.Should().BeFalse();
        await result.Code.Should().BeEqualTo("core_start_failed");
        await clock.Elapsed.Should().BeEqualTo(TimeSpan.FromSeconds(3));
    }

    [Test]
    public async Task InvalidRestartPreservesRunningProcess()
    {
        var configuration = ConfigurationWithTimeout("90");
        await using var harness = new RuntimeConsistencyTestHarness(configuration);
        var profile = await harness.SeedProfileAsync("invalid-restart");
        await harness.StartFakeCoreOnAsync(profile.IndexId);
        var process = harness.Core.Processes.Single();
        configuration[CoreStartupBudget.Key] = "invalid";
        var result = await harness.Runtime.RestartCoreAsync(CancellationToken.None);
        await result.Success.Should().BeFalse();
        await harness.Core.StopCalls.Should().BeEqualTo(0);
        await harness.Core.Processes.Single().Should().BeEqualTo(process);
        await harness.Core.Running.Should().BeTrue();
    }

    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task ExitOrCancellationCleansUpAndReleasesGate(bool cancel)
    {
        await using var harness = new RuntimeConsistencyTestHarness(ConfigurationWithTimeout("300"));
        var profile = await harness.SeedProfileAsync("listener-interrupted");
        var clock = new ListenerClock(harness);
        using var cancellation = new CancellationTokenSource();
        var hooks = harness.Runtime.TestHooks!;
        hooks.IsListening = (_, _) =>
        {
            if (harness.Core.Running)
            {
                if (cancel)
                {
                    cancellation.Cancel();
                }
                else
                {
                    harness.Core.Processes.Clear();
                }
            }
            return Task.FromResult(false);
        };
        var result = await harness.SelectProfileAsync(profile.IndexId, cancellation.Token);
        await result.Success.Should().BeFalse();
        await result.Code.Should().BeEqualTo("core_start_failed");
        await (clock.Elapsed <= TimeSpan.FromMilliseconds(100)).Should().BeTrue();
        await harness.Core.StopCalls.Should().BeEqualTo(1);
        await harness.Core.Processes.Count.Should().BeEqualTo(0);
        harness.AttachFakeCore();
        await harness.StartFakeCoreOnAsync(profile.IndexId).WaitAsync(TimeSpan.FromSeconds(5));
        var stopped = await harness.Runtime.StopCoreAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(5));
        await stopped.Success.Should().BeTrue();
    }

    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task PreSocksNeedsBothProcessesEvenWhenThePortIsOpen(bool bothRunning)
    {
        await using var harness = new RuntimeConsistencyTestHarness(ConfigurationWithTimeout("90"));
        var profile = await harness.SeedProfileAsync("multi-core");
        var hooks = harness.Runtime.TestHooks!;
        var build = hooks.BuildPreflight!;
        hooks.BuildPreflight = async item =>
        {
            var result = await build(item);
            var built = result.BuiltContext;
            return result with { BuiltContext = built with { PreSocksResult = built.MainResult } };
        };
        if (bothRunning)
        {
            harness.Core.BeforeLaunchAsync = (_, _) =>
            {
                harness.Core.Processes.Add(harness.Core.NewIdentity());
                return Task.CompletedTask;
            };
        }
        var result = await harness.SelectProfileAsync(profile.IndexId);
        await result.Success.Should().BeEqualTo(bothRunning);
        await harness.Core.Processes.Count.Should().BeEqualTo(bothRunning ? 2 : 0);
    }

    [Test]
    public async Task CompetingListenerCannotStandInForTrackedCore()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        await CoreListenerOwner.Matches(port, [Environment.ProcessId]).Should().BeTrue();
        if (OperatingSystem.IsWindows() || OperatingSystem.IsLinux())
        {
            await CoreListenerOwner.Matches(port, [int.MaxValue]).Should().BeFalse();
        }
    }

    private sealed class ListenerClock : TimeProvider
    {
        public ListenerClock(RuntimeConsistencyTestHarness harness)
        {
            harness.Runtime.TestHooks!.ListenerClock = this;
            harness.Runtime.TestHooks.ListenerDelay = (duration, token) =>
            {
                token.ThrowIfCancellationRequested();
                Elapsed += duration;
                return Task.CompletedTask;
            };
        }

        public TimeSpan Elapsed { get; private set; }
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp() => Elapsed.Ticks;
    }
}
