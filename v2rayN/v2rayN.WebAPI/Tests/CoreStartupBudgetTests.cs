using System.Diagnostics;
using v2rayN.WebAPI.Configuration;
using v2rayN.WebAPI.Launcher;

namespace v2rayN.WebAPI.Tests;

public class CoreStartupBudgetTests
{
    [Test]
    [Arguments(null, 3)]
    [Arguments("", 3)]
    [Arguments("  ", 3)]
    [Arguments("-2147483648", 1)]
    [Arguments("0", 1)]
    [Arguments("1", 1)]
    [Arguments(" 15 ", 15)]
    [Arguments("300", 300)]
    [Arguments("2147483647", 300)]
    public async Task ListenerUsesClampedSeconds(string? value, int seconds)
    {
        await new CoreStartupBudget(value).Listener.Should().BeEqualTo(TimeSpan.FromSeconds(seconds));
    }

    [Test]
    [Arguments("invalid")]
    [Arguments("1.5")]
    [Arguments("2147483648")]
    [Arguments("-2147483649")]
    public async Task InvalidSettingReportsOnlyTheKey(string value)
    {
        try
        {
            _ = new CoreStartupBudget(value);
        }
        catch (ArgumentException exception)
        {
            await exception.Message.Should().Contain(CoreStartupBudget.Key);
            await exception.Message.Contains(value, StringComparison.Ordinal).Should().BeFalse();
            return;
        }
        throw new InvalidOperationException("Expected the startup configuration to be rejected.");
    }

    [Test]
    [Arguments(null, 30, 35, 60)]
    [Arguments("1", 30, 35, 60)]
    [Arguments("90", 117, 122, 147)]
    [Arguments("301", 327, 332, 357)]
    public async Task OnlyStartupHealthBudgetsGrow(string? input, int launcher, int restart, int update)
    {
        var budget = new CoreStartupBudget(input);
        await budget.Launcher.Should().BeEqualTo(TimeSpan.FromSeconds(launcher));
        await budget.Restart.Should().BeEqualTo(TimeSpan.FromSeconds(restart));
        await budget.UpdateHealth.Should().BeEqualTo(TimeSpan.FromSeconds(update));
        await CoreStartupBudget.OwnerRelease.Should().BeEqualTo(TimeSpan.FromSeconds(35));
    }

    [Test]
    public async Task LauncherAndUpdateAcceptHealthyOwnerAfterEightySeconds()
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var path = Path.Combine(directory.FullName, "instance.lock");
            var intent = Path.Combine(directory.FullName, "intent.json");
            await File.WriteAllTextAsync(intent, """{"wasRunning":true}""");
            await WebInstanceLock.TryAcquire(path, writeOwner: true, out var owner).Should().BeTrue();
            using var held = owner;
            var uri = new Uri("http://127.0.0.1:5080/api/health");
            var budget = new CoreStartupBudget("90");
            var launcher = new SlowOwner();
            var reused = await ExistingInstanceHandler.TryReuseAsync(path, uri, launcher, budget.Launcher, clock: launcher);
            await reused.Existing.Should().BeTrue();

            var plan = new NativeWebUpdatePlan("", "", "", path, uri.ToString(), [], "new", "", "", "old", intent, "", true);
            using var process = Process.GetCurrentProcess();
            var update = new SlowOwner();
            var healthy = await NativeWebUpdateHelper.WaitForExpectedHealthAsync(
                plan, process, plan.ExpectedVersion, budget.UpdateHealth, update, update);
            await healthy.Should().BeTrue();
        }
        finally
        {
            directory.Delete(true);
        }
    }

    private sealed class SlowOwner : TimeProvider, IWebHealthProbe
    {
        private long _ticks;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp() => _ticks;

        public Task<WebHealthProbeResult> ProbeAsync(Uri healthUri, CancellationToken cancellationToken)
        {
            var ready = _ticks > 0;
            _ticks = TimeSpan.FromSeconds(80).Ticks;
            return Task.FromResult(new WebHealthProbeResult(ready, Environment.ProcessId,
                CoreProcessIds: [123], CoreState: "running", WebVersion: "new", CoreProfileId: "profile"));
        }
    }
}
