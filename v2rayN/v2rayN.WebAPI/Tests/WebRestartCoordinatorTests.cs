using v2rayN.WebAPI.Configuration;
using v2rayN.WebAPI.Launcher;

namespace v2rayN.WebAPI.Tests;

public class WebRestartCoordinatorTests
{
    [Test]
    public async Task NativeSelfContainedRestartUsesDetachedBackgroundChildCommand()
    {
        if (!OperatingSystem.IsLinux())
        {
            return;
        }

        var command = WebReplacementCommand.Create(
            "/usr/bin/setsid",
            "/opt/v2rayN.WebAPI",
            null,
            ["--urls", "http://127.0.0.1:5090"]);

        await (command is not null).Should().BeTrue();
        await (command!.LauncherPath == "/usr/bin/setsid").Should().BeTrue();
        await command.Arguments.SequenceEqual([
            "/opt/v2rayN.WebAPI",
            WebLaunchOptions.BackgroundChildFlag,
            "--urls",
            "http://127.0.0.1:5090",
        ]).Should().BeTrue();
        await command.ToProcessStartInfo().UseShellExecute.Should().BeFalse();
    }

    [Test]
    public async Task FrameworkDependentRestartPreservesDotnetDllAndHostArguments()
    {
        if (!OperatingSystem.IsLinux())
        {
            return;
        }

        var processPath = "/usr/bin/dotnet";
        var entryPoint = WebReplacementCommand.GetManagedEntryPoint(processPath, ["/opt/v2rayN/v2rayN.WebAPI.dll", "--urls"]);
        var command = WebReplacementCommand.Create(
            "/usr/bin/setsid",
            processPath,
            entryPoint,
            ["--urls", "http://127.0.0.1:5090", "--contentRoot", "/opt/v2rayN"]);

        await (entryPoint == "/opt/v2rayN/v2rayN.WebAPI.dll").Should().BeTrue();
        await command!.Arguments.SequenceEqual([
            "/usr/bin/dotnet",
            "/opt/v2rayN/v2rayN.WebAPI.dll",
            WebLaunchOptions.BackgroundChildFlag,
            "--urls",
            "http://127.0.0.1:5090",
            "--contentRoot",
            "/opt/v2rayN",
        ]).Should().BeTrue();
        await (WebReplacementCommand.Create("/usr/bin/setsid", processPath, null, []) is null).Should().BeTrue();
    }

    [Test]
    public async Task NativeWindowsRestoreStartsTheExecutableWithoutLinuxSetsid()
    {
        var executable = "/opt/v2rayN.WebAPI.exe";
        var command = WebReplacementCommand.CreateNative(
            isLinux: false,
            isWindows: true,
            setsidPath: null,
            processPath: executable,
            managedEntryPoint: null,
            hostArguments: ["--urls", "http://127.0.0.1:5080"]);

        await (command is not null).Should().BeTrue();
        await command!.LauncherPath.Should().BeEqualTo(Path.GetFullPath(executable));
        await command.CreateNoWindow.Should().BeTrue();
        await command.Arguments.SequenceEqual([
            WebLaunchOptions.BackgroundChildFlag,
            "--urls",
            "http://127.0.0.1:5080",
        ]).Should().BeTrue();
        await command.ToProcessStartInfo().UseShellExecute.Should().BeFalse();
    }

    [Test]
    public async Task SystemdAndContainerOwnRestartWhileNativeLinuxOwnsItsReplacement()
    {
        var systemd = WebLifecyclePlanner.Create(WebLifecycleAction.RestoreAndRestart, true, daemonEnvironment: true, containerEnvironment: false);
        var cgroupManaged = WebStopper.IsSystemdServiceCgroup("0::/system.slice/v2rayn-web.service");
        var cgroupSystemd = WebLifecyclePlanner.Create(WebLifecycleAction.RestoreAndRestart, true, daemonEnvironment: cgroupManaged, containerEnvironment: false);
        var container = WebLifecyclePlanner.Create(WebLifecycleAction.RestoreAndRestart, true, daemonEnvironment: false, containerEnvironment: true);
        var native = WebLifecyclePlanner.Create(WebLifecycleAction.RestoreAndRestart, true, daemonEnvironment: false, containerEnvironment: false);
        var nativeRestart = WebLifecyclePlanner.Create(WebLifecycleAction.Restart, true, daemonEnvironment: false, containerEnvironment: false);
        var stop = WebLifecyclePlanner.Create(WebLifecycleAction.Stop, true, daemonEnvironment: false, containerEnvironment: false);
        var shutdown = WebLifecyclePlanner.Create(WebLifecycleAction.Shutdown, true, daemonEnvironment: false, containerEnvironment: false);

        await systemd.ExitsForSupervisor.Should().BeTrue();
        await cgroupSystemd.ExitsForSupervisor.Should().BeTrue();
        await container.ExitsForSupervisor.Should().BeTrue();
        await systemd.ShouldStartReplacement.Should().BeFalse();
        await cgroupSystemd.ShouldStartReplacement.Should().BeFalse();
        await container.ShouldStartReplacement.Should().BeFalse();
        await native.ShouldStartReplacement.Should().BeTrue();
        await nativeRestart.ShouldStartReplacement.Should().BeTrue();
        await stop.ShouldStartReplacement.Should().BeFalse();
        await shutdown.ShouldStartReplacement.Should().BeFalse();
    }

    [Test]
    public async Task HandoffWaitsForCurrentScopeLockAndDoesNotTouchAnotherDataHome()
    {
        var currentScope = "/data/one/v2rayN.WebAPI.instance.lock";
        var otherScope = "/data/two/v2rayN.WebAPI.instance.lock";
        var ownership = new FakeOwnershipProbe();
        ownership.Set(currentScope, held: true, owner: 111);
        ownership.Set(otherScope, held: true, owner: 222);
        var starter = new FakeProcessStarter(() =>
        {
            var lockWasReleasedBeforeSpawn = !ownership.IsLockHeld(currentScope);
            ownership.Set(currentScope, held: true, owner: 4242);
            return (new FakeReplacementProcess(4242), lockWasReleasedBeforeSpawn);
        });
        var health = new FakeHealthProbe(4242);
        var releasedOldOwner = false;
        async Task Delay(TimeSpan delay, CancellationToken cancellationToken)
        {
            await Task.Delay(TimeSpan.FromMilliseconds(1), cancellationToken);
            if (!releasedOldOwner)
            {
                ownership.Set(currentScope, held: false, owner: null);
                releasedOldOwner = true;
            }
        }

        var coordinator = new NativeWebRestartCoordinator(
            health,
            starter,
            ownership,
            timeout: TimeSpan.FromSeconds(1),
            pollInterval: TimeSpan.FromMilliseconds(1),
            delay: Delay);
        var result = await coordinator.StartReplacementAfterOwnerReleaseAsync(
            currentScope,
            new Uri("http://127.0.0.1:5080/api/health"),
            NewCommand());

        await result.Success.Should().BeTrue();
        await starter.StartCount.Should().BeEqualTo(1);
        await starter.StartObservedReleasedLock.Should().BeTrue();
        await ownership.ObservedPaths.All(path => path == currentScope).Should().BeTrue();
        await ownership.IsLockHeld(otherScope).Should().BeTrue();
        await (health.LastUri == new Uri("http://127.0.0.1:5080/api/health")).Should().BeTrue();
    }

    [Test]
    public async Task HandoffNeverSpawnsWhileOldOwnerStillHoldsLock()
    {
        var lockPath = "/data/current/v2rayN.WebAPI.instance.lock";
        var ownership = new FakeOwnershipProbe();
        ownership.Set(lockPath, held: true, owner: 123);
        var starter = new FakeProcessStarter(() => (new FakeReplacementProcess(456), false));
        var coordinator = new NativeWebRestartCoordinator(
            new FakeHealthProbe(456),
            starter,
            ownership,
            timeout: TimeSpan.FromMilliseconds(30),
            pollInterval: TimeSpan.FromMilliseconds(2));

        var result = await coordinator.StartReplacementAfterOwnerReleaseAsync(
            lockPath,
            new Uri("http://127.0.0.1:5080/api/health"),
            NewCommand());

        await result.Success.Should().BeFalse();
        await result.Message.Should().Contain("did not release");
        await starter.StartCount.Should().BeEqualTo(0);
    }

    [Test]
    public async Task FailedReplacementStartupIsReportedWithoutRetryingOrKillingOtherInstances()
    {
        var lockPath = "/data/current/v2rayN.WebAPI.instance.lock";
        var otherScope = "/data/other/v2rayN.WebAPI.instance.lock";
        var ownership = new FakeOwnershipProbe();
        ownership.Set(otherScope, held: true, owner: 222);
        var starter = new FakeProcessStarter(() => (new FakeReplacementProcess(456, hasExited: true), false));
        var coordinator = new NativeWebRestartCoordinator(
            new FakeHealthProbe(null),
            starter,
            ownership,
            timeout: TimeSpan.FromSeconds(1),
            pollInterval: TimeSpan.FromMilliseconds(1));

        var result = await coordinator.StartReplacementAfterOwnerReleaseAsync(
            lockPath,
            new Uri("http://127.0.0.1:5080/api/health"),
            NewCommand());

        await result.Success.Should().BeFalse();
        await result.Message.Should().Contain("exited before its Web health endpoint");
        await starter.StartCount.Should().BeEqualTo(1);
        await ownership.IsLockHeld(otherScope).Should().BeTrue();
    }

    [Test]
    public async Task HandoffDoesNotAcceptAHealthyDifferentLockOwnerAsTheReplacement()
    {
        const string lockPath = "/data/current/v2rayN.WebAPI.instance.lock";
        var ownership = new FakeOwnershipProbe();
        ownership.Set(lockPath, held: false, owner: null);
        var starter = new FakeProcessStarter(() =>
        {
            ownership.Set(lockPath, held: true, owner: 789);
            return (new FakeReplacementProcess(456), true);
        });
        var coordinator = new NativeWebRestartCoordinator(
            new FakeHealthProbe(789),
            starter,
            ownership,
            timeout: TimeSpan.FromMilliseconds(30),
            pollInterval: TimeSpan.FromMilliseconds(2));

        var result = await coordinator.StartReplacementAfterOwnerReleaseAsync(
            lockPath,
            new Uri("http://127.0.0.1:5080/api/health"),
            NewCommand());

        await result.Success.Should().BeFalse();
        await result.Message.Should().Contain("did not become healthy");
        await result.ReplacementProcessId.Should().BeEqualTo(456);
        await starter.StartCount.Should().BeEqualTo(1);
    }

    [Test]
    public async Task HandoffReportsLockTimeoutWhenDeadlinePassesBetweenClockReads()
    {
        const string lockPath = "/data/current/v2rayN.WebAPI.instance.lock";
        var clock = new ManualTimeProvider(TimeSpan.FromMilliseconds(15));
        var ownership = new FakeOwnershipProbe();
        ownership.Set(lockPath, held: true, owner: 123);
        var starter = new FakeProcessStarter(() => (new FakeReplacementProcess(456), false));
        var coordinator = new NativeWebRestartCoordinator(
            new FakeHealthProbe(456),
            starter,
            ownership,
            timeout: TimeSpan.FromMilliseconds(20),
            pollInterval: TimeSpan.FromMilliseconds(2),
            delay: clock.Delay,
            timeProvider: clock);

        var result = await coordinator.StartReplacementAfterOwnerReleaseAsync(
            lockPath,
            new Uri("http://127.0.0.1:5080/api/health"),
            NewCommand());

        await result.Success.Should().BeFalse();
        await result.Message.Should().Contain("did not release");
        await starter.StartCount.Should().BeEqualTo(0);
        await ownership.ReadOwnerProcessId(lockPath).Should().BeEqualTo(123);
    }

    [Test]
    [Arguments(20, false)]
    [Arguments(30, false)]
    [Arguments(30, true)]
    public async Task HandoffReportsStartupTimeoutWhenHealthProbeExhaustsDeadline(
        int elapsedMilliseconds, bool ownershipChanged)
    {
        const string lockPath = "/data/current/v2rayN.WebAPI.instance.lock";
        var clock = new ManualTimeProvider();
        var ownership = new FakeOwnershipProbe();
        var replacement = new FakeReplacementProcess(456);
        var starter = new FakeProcessStarter(() =>
        {
            ownership.Set(lockPath, held: true, owner: replacement.Id);
            return (replacement, true);
        });
        var health = new FakeHealthProbe(null, () =>
        {
            clock.Advance(TimeSpan.FromMilliseconds(elapsedMilliseconds));
            if (ownershipChanged)
            {
                ownership.Set(lockPath, held: true, owner: 789);
            }
        });
        var coordinator = new NativeWebRestartCoordinator(
            health,
            starter,
            ownership,
            timeout: TimeSpan.FromMilliseconds(20),
            pollInterval: TimeSpan.FromMilliseconds(2),
            delay: clock.Delay,
            timeProvider: clock);

        var result = await coordinator.StartReplacementAfterOwnerReleaseAsync(
            lockPath,
            new Uri("http://127.0.0.1:5080/api/health"),
            NewCommand());

        await result.Success.Should().BeFalse();
        await result.Message.Should().Contain("did not become healthy");
        await result.ReplacementProcessId.Should().BeEqualTo(replacement.Id);
        await starter.StartCount.Should().BeEqualTo(1);
        await replacement.Killed.Should().BeEqualTo(!ownershipChanged);
        await replacement.Disposed.Should().BeTrue();
        await ownership.ReadOwnerProcessId(lockPath).Should().BeEqualTo(ownershipChanged ? 789 : replacement.Id);
    }

    private static WebReplacementCommand NewCommand() => new(
        "/usr/bin/setsid",
        ["/opt/v2rayN.WebAPI", WebLaunchOptions.BackgroundChildFlag],
        "/opt");

    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task SlowReplacementGetsExtraHealthTimeButOldOwnerDoesNot(bool oldOwner)
    {
        const string path = "instance.lock";
        var clock = new ManualTimeProvider();
        var ownership = new FakeOwnershipProbe();
        ownership.Set(path, true, 123);
        var replacement = new FakeReplacementProcess(456);
        var starter = new FakeProcessStarter(() => (replacement, true));
        var coordinator = new NativeWebRestartCoordinator(new FakeHealthProbe(456), starter, ownership,
            timeout: new CoreStartupBudget("90").Restart,
            delay: (duration, token) =>
            {
                clock.Advance(duration);
                if (!oldOwner && clock.GetTimestamp() == TimeSpan.FromSeconds(34).Ticks)
                {
                    ownership.Set(path, false, null);
                }
                if (clock.GetTimestamp() >= TimeSpan.FromSeconds(134).Ticks)
                {
                    ownership.Set(path, true, replacement.Id);
                }
                return Task.CompletedTask;
            }, timeProvider: clock);
        var result = await coordinator.StartReplacementAfterOwnerReleaseAsync(
            path, new Uri("http://127.0.0.1:5080/api/health"), NewCommand());
        await result.Success.Should().BeEqualTo(!oldOwner);
        await starter.StartCount.Should().BeEqualTo(oldOwner ? 0 : 1);
        await replacement.Killed.Should().BeFalse();
        await clock.GetTimestamp().Should().BeEqualTo(TimeSpan.FromSeconds(oldOwner ? 35 : 134).Ticks);
    }

    private sealed class FakeOwnershipProbe : IWebInstanceOwnershipProbe
    {
        private readonly Dictionary<string, (bool Held, int? Owner)> _scopes = new(StringComparer.Ordinal);

        public List<string> ObservedPaths { get; } = [];

        public void Set(string path, bool held, int? owner) => _scopes[path] = (held, owner);

        public bool IsLockHeld(string lockPath)
        {
            ObservedPaths.Add(lockPath);
            return _scopes.GetValueOrDefault(lockPath).Held;
        }

        public int? ReadOwnerProcessId(string lockPath)
        {
            ObservedPaths.Add(lockPath);
            return _scopes.GetValueOrDefault(lockPath).Owner;
        }
    }

    private sealed class FakeProcessStarter(Func<(FakeReplacementProcess Process, bool LockReleased)> start) : IWebReplacementProcessStarter
    {
        public int StartCount { get; private set; }
        public bool StartObservedReleasedLock { get; private set; }

        public IWebReplacementProcess? Start(WebReplacementCommand command)
        {
            StartCount++;
            var result = start();
            StartObservedReleasedLock = result.LockReleased;
            return result.Process;
        }
    }

    private sealed class FakeReplacementProcess(int id, bool hasExited = false) : IWebReplacementProcess
    {
        public int Id { get; } = id;
        public bool HasExited { get; } = hasExited;
        public bool Killed { get; private set; }
        public bool Disposed { get; private set; }

        public void KillTree() => Killed = true;

        public void Dispose() => Disposed = true;
    }

    private sealed class FakeHealthProbe(int? processId, Action? onProbe = null) : IWebHealthProbe
    {
        public Uri? LastUri { get; private set; }

        public Task<WebHealthProbeResult> ProbeAsync(Uri healthUri, CancellationToken cancellationToken)
        {
            LastUri = healthUri;
            onProbe?.Invoke();
            return Task.FromResult(new WebHealthProbeResult(processId.HasValue, processId));
        }
    }

    private sealed class ManualTimeProvider(TimeSpan timestampReadDuration = default) : TimeProvider
    {
        private long _timestamp;

        public override long TimestampFrequency => TimeSpan.TicksPerSecond;

        public override long GetTimestamp()
        {
            var timestamp = _timestamp;
            _timestamp += timestampReadDuration.Ticks;
            return timestamp;
        }

        public void Advance(TimeSpan duration)
        {
            if (duration < TimeSpan.Zero)
            {
                throw new ArgumentOutOfRangeException(nameof(duration));
            }

            _timestamp += duration.Ticks;
        }

        public Task Delay(TimeSpan duration, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Advance(duration);
            return Task.CompletedTask;
        }
    }
}
