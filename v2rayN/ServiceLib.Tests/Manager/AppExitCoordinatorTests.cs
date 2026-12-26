namespace ServiceLib.Tests.Manager;

public class AppExitCoordinatorTests
{
    [Test]
    public async Task TryHandleTerminationSignal_FirstSigterm_RunsCleanupOnceAndRequestsShutdown()
    {
        var cleanupCount = 0;
        var shutdownCount = 0;
        var sequence = new List<string>();
        var shutdownDone = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        using var coordinator = new AppExitCoordinator(
            cleanupAsync: async _ =>
            {
                Interlocked.Increment(ref cleanupCount);
                await Task.Delay(20);
                lock (sequence)
                {
                    sequence.Add("cleanup");
                }
            },
            requestAppShutdown: () =>
            {
                Interlocked.Increment(ref shutdownCount);
                lock (sequence)
                {
                    sequence.Add("shutdown");
                }
                shutdownDone.TrySetResult();
            },
            forceExit: null,
            cleanupTimeout: TimeSpan.FromSeconds(2),
            shutdownGracePeriod: TimeSpan.Zero);

        var firstHandled = coordinator.TryHandleTerminationSignal(PosixSignal.SIGTERM);
        await shutdownDone.Task.WaitAsync(TimeSpan.FromSeconds(5));

        var secondHandled = coordinator.TryHandleTerminationSignal(PosixSignal.SIGTERM);
        await coordinator.RunCleanupOnceAsync();

        await firstHandled.Should().BeTrue();
        await secondHandled.Should().BeFalse();
        await cleanupCount.Should().BeEqualTo(1);
        await shutdownCount.Should().BeEqualTo(1);
        await sequence.Count.Should().BeEqualTo(2);
        await sequence[0].Should().BeEqualTo("cleanup");
        await sequence[1].Should().BeEqualTo("shutdown");
    }

    [Test]
    public async Task ConcurrentExitTriggers_SigtermProcessExitAndRunCleanup_RunCleanupOnce()
    {
        var cleanupCount = 0;
        var cleanupStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var cleanupRelease = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var shutdownDone = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        using var coordinator = new AppExitCoordinator(
            cleanupAsync: async _ =>
            {
                Interlocked.Increment(ref cleanupCount);
                cleanupStarted.TrySetResult();
                await cleanupRelease.Task;
            },
            requestAppShutdown: () => shutdownDone.TrySetResult(),
            forceExit: null,
            cleanupTimeout: TimeSpan.FromSeconds(5),
            shutdownGracePeriod: TimeSpan.Zero);

        var handled = coordinator.TryHandleTerminationSignal(PosixSignal.SIGTERM);
        await handled.Should().BeTrue();
        await cleanupStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));

        var concurrentRunTask = coordinator.RunCleanupOnceAsync();
        var processExitTask = Task.Run(() => coordinator.HandleProcessExit());

        await Task.Delay(50);
        await concurrentRunTask.IsCompleted.Should().BeFalse();
        await processExitTask.IsCompleted.Should().BeFalse();
        await shutdownDone.Task.IsCompleted.Should().BeFalse();

        cleanupRelease.TrySetResult();

        await Task.WhenAll(concurrentRunTask, processExitTask, shutdownDone.Task).WaitAsync(TimeSpan.FromSeconds(5));
        await coordinator.WaitForCleanup(TimeSpan.FromSeconds(1)).Should().BeTrue();
        await cleanupCount.Should().BeEqualTo(1);
    }

    [Test]
    public async Task WaitForCleanup_OnSingleThreadedSynchronizationContext_DoesNotDeadlock()
    {
        var cleanupCompleted = false;
        using var coordinator = new AppExitCoordinator(
            cleanupAsync: async _ =>
            {
                await Task.Yield();
                await Task.Delay(25);
                cleanupCompleted = true;
            },
            cleanupTimeout: TimeSpan.FromSeconds(2));

        var previousContext = SynchronizationContext.Current;
        var blockingContext = new RejectingSyncContext();
        try
        {
            SynchronizationContext.SetSynchronizationContext(blockingContext);
            var completed = coordinator.WaitForCleanup(TimeSpan.FromSeconds(2));
            await completed.Should().BeTrue();
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(previousContext);
        }

        await cleanupCompleted.Should().BeTrue();
        await blockingContext.PostCount.Should().BeEqualTo(0);
    }

    [Test]
    public async Task RunCleanupOnceAsync_WhenCleanupHangs_CompletesWithinBoundedTimeoutAndCancelsToken()
    {
        var tokenCanceled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var shutdownDone = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var hangGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        using var coordinator = new AppExitCoordinator(
            cleanupAsync: async ct =>
            {
                using var _ = ct.Register(() => tokenCanceled.TrySetResult());
                await hangGate.Task;
            },
            requestAppShutdown: () => shutdownDone.TrySetResult(),
            forceExit: null,
            cleanupTimeout: TimeSpan.FromMilliseconds(100),
            shutdownGracePeriod: TimeSpan.Zero);

        var sw = Stopwatch.StartNew();
        await coordinator.TryHandleTerminationSignal(PosixSignal.SIGTERM).Should().BeTrue();
        await shutdownDone.Task.WaitAsync(TimeSpan.FromSeconds(2));
        await tokenCanceled.Task.WaitAsync(TimeSpan.FromSeconds(2));
        await coordinator.RunCleanupOnceAsync().WaitAsync(TimeSpan.FromSeconds(2));
        sw.Stop();

        await sw.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(2));
        hangGate.TrySetResult();
    }

    [Test]
    public async Task TryHandleTerminationSignal_WhenNotDisposed_InvokesForceExitAfterGracePeriod()
    {
        var exitCodeTcs = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);

        using var coordinator = new AppExitCoordinator(
            cleanupAsync: _ => Task.CompletedTask,
            requestAppShutdown: () => { },
            forceExit: code => exitCodeTcs.TrySetResult(code),
            cleanupTimeout: TimeSpan.FromSeconds(2),
            shutdownGracePeriod: TimeSpan.FromMilliseconds(40));

        await coordinator.TryHandleTerminationSignal(PosixSignal.SIGTERM).Should().BeTrue();
        var exitCode = await exitCodeTcs.Task.WaitAsync(TimeSpan.FromSeconds(3));
        await exitCode.Should().BeEqualTo(0);
    }

    [Test]
    public async Task Dispose_BeforeGracePeriodExpires_CancelsForceExit()
    {
        var forceExitCount = 0;
        var shutdownDone = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var coordinator = new AppExitCoordinator(
            cleanupAsync: _ => Task.CompletedTask,
            requestAppShutdown: () => shutdownDone.TrySetResult(),
            forceExit: _ => Interlocked.Increment(ref forceExitCount),
            cleanupTimeout: TimeSpan.FromSeconds(2),
            shutdownGracePeriod: TimeSpan.FromSeconds(5));

        await coordinator.TryHandleTerminationSignal(PosixSignal.SIGTERM).Should().BeTrue();
        await shutdownDone.Task.WaitAsync(TimeSpan.FromSeconds(2));
        coordinator.Dispose();

        await Task.Delay(120);
        await forceExitCount.Should().BeEqualTo(0);
    }

    [Test]
    public async Task RunCleanupOnceAsync_WhenCleanupThrows_DoesNotThrowAndStillRequestsShutdown()
    {
        var shutdownDone = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        using var coordinator = new AppExitCoordinator(
            cleanupAsync: _ => throw new InvalidOperationException("simulated cleanup error"),
            requestAppShutdown: () => shutdownDone.TrySetResult(),
            cleanupTimeout: TimeSpan.FromSeconds(2),
            shutdownGracePeriod: TimeSpan.Zero);

        await coordinator.TryHandleTerminationSignal(PosixSignal.SIGTERM).Should().BeTrue();
        await shutdownDone.Task.WaitAsync(TimeSpan.FromSeconds(2));
        await coordinator.WaitForCleanup(TimeSpan.FromSeconds(1)).Should().BeTrue();
    }

    [Test]
    public async Task RegisterPosixSignalsAndProcessExit_SmokeTest_DoesNotThrow()
    {
        using var coordinator = new AppExitCoordinator(_ => Task.CompletedTask);
        coordinator.RegisterProcessExit();
        coordinator.RegisterPosixSignals();
        coordinator.Dispose();
        await Task.CompletedTask;
    }

    private sealed class RejectingSyncContext : SynchronizationContext
    {
        public int PostCount { get; private set; }

        public override void Post(SendOrPostCallback d, object? state)
        {
            PostCount++;
            // Intentionally do not run callbacks on the blocked caller thread;
            // if cleanup captured this SynchronizationContext, WaitForCleanup would deadlock.
        }
    }
}
