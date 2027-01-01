namespace ServiceLib.Services;

public class ProcessService : IDisposable
{
    private readonly Process _process;
    private readonly Func<bool, string, Task>? _updateFunc;
    private readonly bool _displayLog;
    private bool _isDisposed;
    private const int PosixSigTerm = 15;

    [DllImport("libc", EntryPoint = "kill", SetLastError = true)]
    private static extern int PosixKill(int pid, int sig);

    public event EventHandler? Exited;

    public int Id => _process.Id;
    public IntPtr Handle => _process.Handle;
    public bool HasExited
    {
        get
        {
            if (_isDisposed)
            {
                return true;
            }
            try
            {
                return _process.HasExited;
            }
            catch
            {
                return true;
            }
        }
    }

    public ProcessService(
        string fileName,
        string arguments,
        string workingDirectory,
        bool displayLog,
        bool redirectInput,
        Dictionary<string, string>? environmentVars,
        Func<bool, string, Task>? updateFunc)
    {
        _updateFunc = updateFunc;
        _displayLog = displayLog;

        _process = new Process
        {
            StartInfo = new ProcessStartInfo
            {
                FileName = fileName,
                Arguments = arguments,
                WorkingDirectory = workingDirectory,
                UseShellExecute = false,
                RedirectStandardInput = redirectInput,
                RedirectStandardOutput = displayLog,
                RedirectStandardError = displayLog,
                CreateNoWindow = true,
                StandardOutputEncoding = displayLog ? Encoding.UTF8 : null,
                StandardErrorEncoding = displayLog ? Encoding.UTF8 : null,
            },
            EnableRaisingEvents = true
        };

        if (environmentVars != null)
        {
            foreach (var kv in environmentVars)
            {
                _process.StartInfo.Environment[kv.Key] = kv.Value;
            }
        }

        RegisterEventHandlers();
    }

    public async Task StartAsync(string pwd = null)
    {
        _process.Start();

        if (_process.StartInfo.RedirectStandardOutput)
        {
            _process.BeginOutputReadLine();
            _process.BeginErrorReadLine();
        }

        if (_process.StartInfo.RedirectStandardInput)
        {
            await Task.Delay(10);
            await _process.StandardInput.WriteLineAsync(pwd);
        }
    }

    public async Task StopAsync(CancellationToken cancellationToken = default)
    {
        if (HasExited)
        {
            return;
        }

        try
        {
            if (_process.StartInfo.RedirectStandardOutput)
            {
                try
                {
                    _process.CancelOutputRead();
                }
                catch { }
                try
                {
                    _process.CancelErrorRead();
                }
                catch { }
            }

            if (!OperatingSystem.IsWindows() && TrySendPosixSigTerm(_process.Id))
            {
                using var gracefulCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                gracefulCts.CancelAfter(TimeSpan.FromSeconds(1));
                try
                {
                    await _process.WaitForExitAsync(gracefulCts.Token);
                }
                catch (OperationCanceledException)
                {
                    // Did not exit gracefully within timeout; escalate to force-kill.
                }
                catch (InvalidOperationException)
                {
                    // Process already exited.
                }

                if (HasExited)
                {
                    return;
                }
            }

            var killSignaled = false;
            try
            {
                _process.Kill(entireProcessTree: true);
                killSignaled = true;
            }
            catch
            {
                try
                {
                    _process.Kill();
                    killSignaled = true;
                }
                catch { }
            }

            if (killSignaled && !HasExited)
            {
                using var waitCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                waitCts.CancelAfter(TimeSpan.FromSeconds(3));
                try
                {
                    await _process.WaitForExitAsync(waitCts.Token);
                }
                catch (OperationCanceledException)
                {
                    // Process did not exit within timeout or caller cancelled.
                }
                catch (InvalidOperationException)
                {
                    // Process already exited.
                }
            }
        }
        catch (Exception ex)
        {
            await _updateFunc?.Invoke(true, ex.Message);
        }
    }

    private void RegisterEventHandlers()
    {
        DataReceivedEventHandler? dataHandler = null;
        if (_displayLog)
        {
            dataHandler = (sender, e) =>
            {
                if (e.Data.IsNotEmpty())
                {
                    _ = _updateFunc?.Invoke(false, e.Data + Environment.NewLine);
                }
            };

            _process.OutputDataReceived += dataHandler;
            _process.ErrorDataReceived += dataHandler;
        }

        _process.Exited += (s, e) =>
        {
            try
            {
                if (dataHandler != null)
                {
                    _process.OutputDataReceived -= dataHandler;
                    _process.ErrorDataReceived -= dataHandler;
                }
            }
            catch
            {
            }

            try
            {
                Exited?.Invoke(this, e);
            }
            catch
            {
            }
        };
    }

    public void Dispose()
    {
        if (_isDisposed)
        {
            return;
        }

        try
        {
            if (!HasExited)
            {
                try
                {
                    _process.CancelOutputRead();
                }
                catch { }
                try
                {
                    _process.CancelErrorRead();
                }
                catch { }

                try
                {
                    _process.Kill(entireProcessTree: true);
                }
                catch
                {
                    try
                    {
                        _process.Kill();
                    }
                    catch { }
                }
            }

            _process.Dispose();
        }
        catch (Exception ex)
        {
            _updateFunc?.Invoke(true, ex.Message);
        }

        _isDisposed = true;
        GC.SuppressFinalize(this);
    }

    private static bool TrySendPosixSigTerm(int pid)
    {
        if (OperatingSystem.IsWindows() || pid <= 0)
        {
            return false;
        }
        try
        {
            return PosixKill(pid, PosixSigTerm) == 0;
        }
        catch
        {
            return false;
        }
    }
}
