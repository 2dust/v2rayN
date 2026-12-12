namespace ServiceLib.Manager;

public sealed class AppExitCoordinator : IDisposable
{
    public static readonly TimeSpan DefaultCleanupTimeout = TimeSpan.FromSeconds(5);
    public static readonly TimeSpan DefaultShutdownGracePeriod = TimeSpan.FromMilliseconds(1500);

    private readonly Func<CancellationToken, Task> _cleanupAsync;
    private readonly Action? _requestAppShutdown;
    private readonly Action<int>? _forceExit;
    private readonly TimeSpan _cleanupTimeout;
    private readonly TimeSpan _shutdownGracePeriod;
    private readonly Lock _gate = new();
    private readonly List<IDisposable> _registrations = [];
    private readonly CancellationTokenSource _disposeCts = new();

    private Task? _cleanupTask;
    private int _signalHandled;
    private bool _processExitRegistered;
    private bool _signalsRegistered;
    private bool _disposed;

    public AppExitCoordinator(
        Func<CancellationToken, Task> cleanupAsync,
        Action? requestAppShutdown = null,
        Action<int>? forceExit = null,
        TimeSpan? cleanupTimeout = null,
        TimeSpan? shutdownGracePeriod = null)
    {
        ArgumentNullException.ThrowIfNull(cleanupAsync);

        _cleanupAsync = cleanupAsync;
        _requestAppShutdown = requestAppShutdown;
        _forceExit = forceExit;
        _cleanupTimeout = cleanupTimeout ?? DefaultCleanupTimeout;
        _shutdownGracePeriod = shutdownGracePeriod ?? DefaultShutdownGracePeriod;

        if (_cleanupTimeout <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(cleanupTimeout));
        }

        if (_shutdownGracePeriod < TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(shutdownGracePeriod));
        }
    }

    public Task RunCleanupOnceAsync()
    {
        lock (_gate)
        {
            _cleanupTask ??= Task.Run(ExecuteCleanupAsync);
            return _cleanupTask;
        }
    }

    public bool WaitForCleanup(TimeSpan? timeout = null)
    {
        var task = RunCleanupOnceAsync();
        if (task.IsCompleted)
        {
            return true;
        }

        var waitTimeout = timeout ?? (_cleanupTimeout + TimeSpan.FromMilliseconds(500));
        try
        {
            return task.Wait(waitTimeout);
        }
        catch
        {
            return true;
        }
    }

    public void RegisterProcessExit()
    {
        lock (_gate)
        {
            if (_disposed || _processExitRegistered)
            {
                return;
            }

            AppDomain.CurrentDomain.ProcessExit += OnProcessExit;
            _processExitRegistered = true;
        }
    }

    public void RegisterPosixSignals(bool includeSigInt = true)
    {
        lock (_gate)
        {
            if (_disposed || _signalsRegistered)
            {
                return;
            }

            TryRegisterSignal(PosixSignal.SIGTERM);
            if (includeSigInt)
            {
                TryRegisterSignal(PosixSignal.SIGINT);
            }

            _signalsRegistered = true;
        }
    }

    public void HandleProcessExit()
    {
        WaitForCleanup();
    }

    public bool TryHandleTerminationSignal(PosixSignal signal)
    {
        CancellationToken disposeToken;
        lock (_gate)
        {
            if (_disposed)
            {
                return false;
            }

            disposeToken = _disposeCts.Token;
        }

        if (Interlocked.Exchange(ref _signalHandled, 1) != 0)
        {
            return false;
        }

        _ = Task.Run(async () =>
        {
            try
            {
                Logging.SaveLog($"Received termination signal: {signal}");
                await RunCleanupOnceAsync().ConfigureAwait(false);
                _requestAppShutdown?.Invoke();

                if (_forceExit != null)
                {
                    if (_shutdownGracePeriod > TimeSpan.Zero)
                    {
                        await Task.Delay(_shutdownGracePeriod, disposeToken).ConfigureAwait(false);
                    }

                    lock (_gate)
                    {
                        if (_disposed)
                        {
                            return;
                        }
                    }

                    _forceExit(0);
                }
            }
            catch (OperationCanceledException)
            {
                // Coordinator disposed after normal shutdown completed
            }
            catch (ObjectDisposedException)
            {
                // Coordinator disposed after normal shutdown completed
            }
            catch (Exception ex)
            {
                Logging.SaveLog("Termination signal handling failed", ex);
                lock (_gate)
                {
                    if (_disposed)
                    {
                        return;
                    }
                }
                _forceExit?.Invoke(1);
            }
        });

        return true;
    }

    private async Task ExecuteCleanupAsync()
    {
        using var cts = new CancellationTokenSource(_cleanupTimeout);
        Task? cleanupTask = null;
        try
        {
            cleanupTask = Task.Run(() => _cleanupAsync(cts.Token), CancellationToken.None);
            await cleanupTask.WaitAsync(_cleanupTimeout).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            cts.Cancel();
            if (cleanupTask != null)
            {
                _ = cleanupTask.ContinueWith(static t => _ = t.Exception, TaskContinuationOptions.OnlyOnFaulted);
            }
            Logging.SaveLog($"AppExit cleanup timed out after {_cleanupTimeout.TotalMilliseconds:F0} ms.");
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested)
        {
            Logging.SaveLog($"AppExit cleanup timed out after {_cleanupTimeout.TotalMilliseconds:F0} ms.");
        }
        catch (Exception ex)
        {
            Logging.SaveLog("AppExit cleanup failed", ex);
        }
    }

    private void TryRegisterSignal(PosixSignal signal)
    {
        try
        {
            var registration = PosixSignalRegistration.Create(signal, HandlePosixSignal);
            _registrations.Add(registration);
        }
        catch (PlatformNotSupportedException)
        {
            // SIGTERM is not supported on Windows; ignore gracefully.
        }
        catch (Exception ex)
        {
            Logging.SaveLog($"Failed to register signal {signal}", ex);
        }
    }

    private void HandlePosixSignal(PosixSignalContext context)
    {
        if (TryHandleTerminationSignal(context.Signal))
        {
            context.Cancel = true;
        }
    }

    private void OnProcessExit(object? sender, EventArgs e)
    {
        HandleProcessExit();
    }

    public void Dispose()
    {
        List<IDisposable> registrations;
        bool unregisterProcessExit;

        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            unregisterProcessExit = _processExitRegistered;
            _processExitRegistered = false;
            _signalsRegistered = false;
            registrations = [.. _registrations];
            _registrations.Clear();
        }

        if (unregisterProcessExit)
        {
            AppDomain.CurrentDomain.ProcessExit -= OnProcessExit;
        }

        foreach (var registration in registrations)
        {
            try
            {
                registration.Dispose();
            }
            catch
            {
                // Ignore disposal errors on shutdown
            }
        }

        try
        {
            _disposeCts.Cancel();
            _disposeCts.Dispose();
        }
        catch
        {
            // Ignore disposal errors on shutdown
        }
    }
}
