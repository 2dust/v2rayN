namespace ServiceLib.Manager;

/// <summary>
/// Core process processing class
/// </summary>
public class CoreManager
{
    private static readonly Lazy<CoreManager> _instance = new(() => new());
    public static CoreManager Instance => _instance.Value;
    private Config _config;

    [SupportedOSPlatform("windows")]
    private WindowsJobService? _processJob;

    private ProcessService? _processService;
    private ProcessService? _processPreService;
    private bool _linuxSudo = false;
    private Func<bool, string, Task>? _updateFunc;
    private const string _tag = "CoreHandler";

    private readonly SemaphoreSlim _lifecycleLock = new(1, 1);
    private readonly Lock _ctsLock = new();
    private CancellationTokenSource? _activeLoadCts;
    private long _sessionVersion;
    private bool _isTunRunning;
    private CoreConfigContext? _activeMainContext;
    private CoreConfigContext? _activePreContext;
    private int _tunRecoveryAttempts;
    private DateTime _sessionStartedUtc = DateTime.MinValue;
    private DateTime _lastTunRecoveryUtc = DateTime.MinValue;
    private const int _maxTunRecoveryAttempts = 3;
    private static readonly int[] _tunRecoveryBackoffMs = [500, 1500, 3000];
    private static readonly TimeSpan _tunRecoveryResetWindow = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan _tunMinUptimeForRecovery = TimeSpan.FromSeconds(3);

    public async Task Init(Config config, Func<bool, string, Task> updateFunc)
    {
        _config = config;
        _updateFunc = updateFunc;

        //Copy the bin folder to the storage location (for init)
        if (Environment.GetEnvironmentVariable(Global.LocalAppData) == "1")
        {
            var fromPath = Utils.GetBaseDirectory("bin");
            var toPath = Utils.GetBinPath("");
            if (fromPath != toPath)
            {
                FileUtils.CopyDirectory(fromPath, toPath, true, false);
            }
        }

        if (Utils.IsNonWindows())
        {
            var coreInfo = CoreInfoManager.Instance.GetCoreInfo();
            foreach (var it in coreInfo)
            {
                if (it.CoreType == ECoreType.v2rayN)
                {
                    if (Utils.UpgradeAppExists(out var upgradeFileName))
                    {
                        await Utils.SetLinuxChmod(upgradeFileName);
                    }
                    continue;
                }

                foreach (var name in it.CoreExes)
                {
                    var exe = Utils.GetBinPath(Utils.GetExeName(name), it.CoreType.ToString());
                    if (File.Exists(exe))
                    {
                        await Utils.SetLinuxChmod(exe);
                    }
                }
            }
        }
    }

    /// <param name="mainContext">Resolved main context (with pre-socks ports already merged if applicable).</param>
    /// <param name="preContext">Optional pre-socks context passed to <see cref="CoreStartPreService"/>.</param>
    public async Task LoadCore(CoreConfigContext? mainContext, CoreConfigContext? preContext, CancellationToken cancellationToken = default)
    {
        if (mainContext == null)
        {
            await UpdateFunc(false, ResUI.CheckServerSettings);
            return;
        }

        var opCts = BeginNewOperationCts(cancellationToken);
        var lockAcquired = false;
        try
        {
            await _lifecycleLock.WaitAsync(opCts.Token);
            lockAcquired = true;
            await LoadCoreInternalAsync(mainContext, preContext, isRecovery: false, opCts.Token);
        }
        catch (OperationCanceledException)
        {
            // Superseded by a newer reload/stop request.
        }
        finally
        {
            if (lockAcquired)
            {
                _lifecycleLock.Release();
            }
            ReleaseOperationCts(opCts);
        }
    }

    private async Task<bool> LoadCoreInternalAsync(
        CoreConfigContext mainContext,
        CoreConfigContext? preContext,
        bool isRecovery,
        CancellationToken cancellationToken)
    {
        var node = mainContext.Node;
        var nextTunEnabled = mainContext.IsTunEnabled || preContext?.IsTunEnabled == true;

        if (!isRecovery)
        {
            await UpdateFunc(false, $"{node.GetSummary()}");
            await UpdateFunc(false, $"{Utils.GetRuntimeInfo()}");
            await UpdateFunc(false, string.Format(ResUI.StartService, DateTime.Now.ToString("yyyy/MM/dd HH:mm:ss")));
        }

        await CoreStopInternalAsync(willEnableTun: nextTunEnabled, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();

        var fileName = Utils.GetBinConfigPath(Global.CoreConfigFileName);
        var result = await CoreConfigHandler.GenerateClientConfig(mainContext, fileName);
        if (result.Success != true)
        {
            await UpdateFunc(true, result.Msg);
            return false;
        }

        cancellationToken.ThrowIfCancellationRequested();

        var startPreTunFirst = preContext?.IsTunEnabled == true;
        try
        {
            if (startPreTunFirst)
            {
                // Start the TUN pre-service and wait for the TUN adapter/routes to come up BEFORE
                // launching the main proxy core (e.g. TUIC / ShadowQUIC / Hysteria2). Otherwise
                // early System Proxy traffic or eager-connect cores open UDP/QUIC sockets over the
                // physical NIC and get hijacked mid-handshake when TUN takes over 0.0.0.0/0.
                var existingTunNames = NetworkUtils.GetTunInterfaceNames();
                if (!await CoreStartPreService(preContext, requireMainProcess: false))
                {
                    return false;
                }
                _isTunRunning = true;

                if (!await NetworkUtils.WaitForTunReadyAsync(
                        existingTunNames,
                        () => _processPreService is not { HasExited: false },
                        cancellationToken))
                {
                    await CoreStopInternalAsync(willEnableTun: false, CancellationToken.None);
                    await UpdateFunc(true, ResUI.FailedToRunCore);
                    return false;
                }

                cancellationToken.ThrowIfCancellationRequested();

                if (!await CoreStart(mainContext))
                {
                    await CoreStopInternalAsync(willEnableTun: false, CancellationToken.None);
                    return false;
                }

                if (!await WaitForProxyPort(preContext, cancellationToken))
                {
                    await CoreStopInternalAsync(willEnableTun: false, CancellationToken.None);
                    await UpdateFunc(true, ResUI.FailedToRunCore);
                    return false;
                }
            }
            else
            {
                if (!await CoreStart(mainContext))
                {
                    return false;
                }

                if (!await WaitForProxyPort(preContext, cancellationToken))
                {
                    await UpdateFunc(true, ResUI.FailedToRunCore);
                    return false;
                }

                cancellationToken.ThrowIfCancellationRequested();

                if (!await CoreStartPreService(preContext))
                {
                    // Keep the ordinary proxy core available when only the optional TUN
                    // protection core failed. The error is reported above and the caller
                    // must not treat this as a successful TUN startup.
                    return false;
                }
            }
        }
        catch (OperationCanceledException)
        {
            await StopRunningProcessesAsync();
            throw;
        }

        var currentVersion = Volatile.Read(ref _sessionVersion);
        _isTunRunning = nextTunEnabled;
        _sessionStartedUtc = DateTime.UtcNow;
        _activeMainContext = mainContext;
        _activePreContext = preContext;
        if (!isRecovery)
        {
            _tunRecoveryAttempts = 0;
        }

        AppManager.Instance.RunningCoreType = preContext?.RunCoreType ?? mainContext.RunCoreType;

        if (_isTunRunning)
        {
            AttachTunCrashWatcher(_processService, currentVersion, "main");
            AttachTunCrashWatcher(_processPreService, currentVersion, "tun");
        }

        if (_processService != null)
        {
            await UpdateFunc(true, $"{node.GetSummary()}");
        }

        return true;
    }

    public async Task<ProcessService?> LoadCoreConfigSpeedtest(List<ServerTestItem> selecteds)
    {
        var coreType = selecteds.FirstOrDefault()?.CoreType == ECoreType.sing_box ? ECoreType.sing_box : ECoreType.Xray;
        var fileName = string.Format(Global.CoreSpeedtestConfigFileName, Utils.GetGuid(false));
        var configPath = Utils.GetBinConfigPath(fileName);
        var result = await CoreConfigHandler.GenerateClientSpeedtestConfig(_config, configPath, selecteds, coreType);
        await UpdateFunc(false, result.Msg);
        if (result.Success != true)
        {
            return null;
        }

        await UpdateFunc(false, string.Format(ResUI.StartService, DateTime.Now.ToString("yyyy/MM/dd HH:mm:ss")));
        await UpdateFunc(false, configPath);

        var coreInfo = CoreInfoManager.Instance.GetCoreInfo(coreType);
        return await RunProcess(coreInfo, fileName, true, false);
    }

    public async Task<ProcessService?> LoadCoreConfigSpeedtest(ServerTestItem testItem)
    {
        var node = await ConfigDbQuery.GetProfileItem(testItem.IndexId);
        if (node is null)
        {
            return null;
        }

        var fileName = string.Format(Global.CoreSpeedtestConfigFileName, Utils.GetGuid(false));
        var configPath = Utils.GetBinConfigPath(fileName);
        var (context, _) = await CoreConfigContextBuilder.Build(_config, node);
        var result = await CoreConfigHandler.GenerateClientSpeedtestConfig(_config, context, testItem, configPath);
        if (result.Success != true)
        {
            return null;
        }

        var coreType = context.RunCoreType;
        var coreInfo = CoreInfoManager.Instance.GetCoreInfo(coreType);
        return await RunProcess(coreInfo, fileName, true, false);
    }

    public async Task CoreStop(CancellationToken cancellationToken = default)
    {
        var opCts = BeginNewOperationCts(cancellationToken);
        var lockAcquired = false;
        try
        {
            await _lifecycleLock.WaitAsync(opCts.Token);
            lockAcquired = true;
            await CoreStopInternalAsync(willEnableTun: false, opCts.Token);
        }
        catch (OperationCanceledException)
        {
            // Superseded by a newer reload/stop request.
        }
        finally
        {
            if (lockAcquired)
            {
                _lifecycleLock.Release();
            }
            ReleaseOperationCts(opCts);
        }
    }

    private async Task CoreStopInternalAsync(bool willEnableTun, CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref _sessionVersion);
        _activeMainContext = null;
        _activePreContext = null;
        _sessionStartedUtc = DateTime.MinValue;
        var wasTunRunning = _isTunRunning;
        _isTunRunning = false;

        await StopRunningProcessesAsync();

        if (wasTunRunning || willEnableTun)
        {
            if (Utils.IsWindows())
            {
                await WindowsUtils.RemoveTunDevice(cancellationToken);
            }
            await NetworkUtils.WaitForTunTeardownAsync(waitForPhysicalGateway: willEnableTun, cancellationToken);
        }
    }

    private async Task StopRunningProcessesAsync()
    {
        try
        {
            if (_linuxSudo)
            {
                await CoreAdminManager.Instance.KillProcessAsLinuxSudo();
                _linuxSudo = false;
            }

            // Stop pre-service (TUN) first so routes/Wintun begin releasing immediately.
            if (_processPreService != null)
            {
                await _processPreService.StopAsync();
                _processPreService.Dispose();
                _processPreService = null;
            }

            if (_processService != null)
            {
                await _processService.StopAsync();
                _processService.Dispose();
                _processService = null;
            }
        }
        catch (Exception ex)
        {
            Logging.SaveLog(_tag, ex);
        }
    }

    private CancellationTokenSource BeginNewOperationCts(CancellationToken externalToken)
    {
        CancellationTokenSource? previous;
        var next = CancellationTokenSource.CreateLinkedTokenSource(externalToken);
        lock (_ctsLock)
        {
            previous = _activeLoadCts;
            _activeLoadCts = next;
        }
        try
        {
            previous?.Cancel();
        }
        catch { }
        return next;
    }

    private CancellationTokenSource? TryBeginRecoveryCts(long expectedSessionVersion)
    {
        lock (_ctsLock)
        {
            if (Volatile.Read(ref _sessionVersion) != expectedSessionVersion || _activeLoadCts != null)
            {
                return null;
            }
            var cts = new CancellationTokenSource();
            _activeLoadCts = cts;
            return cts;
        }
    }

    private void ReleaseOperationCts(CancellationTokenSource cts)
    {
        lock (_ctsLock)
        {
            if (ReferenceEquals(_activeLoadCts, cts))
            {
                _activeLoadCts = null;
            }
        }
        cts.Dispose();
    }

    private void AttachTunCrashWatcher(ProcessService? proc, long sessionVersion, string role)
    {
        if (proc is null)
        {
            return;
        }

        proc.Exited += (_, _) =>
        {
            if (Volatile.Read(ref _sessionVersion) != sessionVersion)
            {
                return;
            }

            _ = Task.Run(() => HandleUnexpectedTunExitAsync(sessionVersion, role));
        };

        if (proc.HasExited && Volatile.Read(ref _sessionVersion) == sessionVersion)
        {
            _ = Task.Run(() => HandleUnexpectedTunExitAsync(sessionVersion, role));
        }
    }

    private async Task HandleUnexpectedTunExitAsync(long crashedVersion, string role)
    {
        var recoveryCts = TryBeginRecoveryCts(crashedVersion);
        if (recoveryCts is null)
        {
            return;
        }

        var lockAcquired = false;
        try
        {
            await _lifecycleLock.WaitAsync(recoveryCts.Token);
            lockAcquired = true;

            if (Volatile.Read(ref _sessionVersion) != crashedVersion
                || !_isTunRunning
                || _activeMainContext is null)
            {
                return;
            }

            var mainContext = _activeMainContext;
            var preContext = _activePreContext;

            var uptime = _sessionStartedUtc == DateTime.MinValue
                ? TimeSpan.Zero
                : DateTime.UtcNow - _sessionStartedUtc;
            if (uptime < _tunMinUptimeForRecovery)
            {
                await UpdateFunc(true, $"TUN core ({role}) exited shortly after startup ({Math.Max(0, (int)uptime.TotalMilliseconds)}ms); stopping TUN to restore network without auto-rebuild.");
                await CoreStopInternalAsync(willEnableTun: false, CancellationToken.None);
                return;
            }

            var now = DateTime.UtcNow;
            if (_lastTunRecoveryUtc != DateTime.MinValue
                && now - _lastTunRecoveryUtc > _tunRecoveryResetWindow)
            {
                _tunRecoveryAttempts = 0;
            }

            if (_tunRecoveryAttempts >= _maxTunRecoveryAttempts)
            {
                await UpdateFunc(true, $"TUN core ({role}) exited unexpectedly; max rebuild attempts ({_maxTunRecoveryAttempts}) reached, stopping TUN to restore network.");
                await CoreStopInternalAsync(willEnableTun: false, CancellationToken.None);
                return;
            }

            // Immediately stop surviving processes & clean TUN before backoff so traffic isn't blackholed.
            await CoreStopInternalAsync(willEnableTun: false, CancellationToken.None);

            while (_tunRecoveryAttempts < _maxTunRecoveryAttempts)
            {
                recoveryCts.Token.ThrowIfCancellationRequested();

                var attemptIndex = _tunRecoveryAttempts;
                _tunRecoveryAttempts++;
                _lastTunRecoveryUtc = DateTime.UtcNow;

                var backoffMs = _tunRecoveryBackoffMs[Math.Min(attemptIndex, _tunRecoveryBackoffMs.Length - 1)];
                await UpdateFunc(false, $"TUN core ({role}) exited unexpectedly; rebuilding TUN ({_tunRecoveryAttempts}/{_maxTunRecoveryAttempts}) in {backoffMs}ms...");

                await Task.Delay(backoffMs, recoveryCts.Token);

                var rebuilt = await LoadCoreInternalAsync(mainContext, preContext, isRecovery: true, recoveryCts.Token);
                if (rebuilt)
                {
                    return;
                }

                await CoreStopInternalAsync(willEnableTun: false, CancellationToken.None);
            }

            await UpdateFunc(true, $"TUN rebuild failed after {_maxTunRecoveryAttempts} attempts; TUN has been stopped to restore network.");
        }
        catch (OperationCanceledException)
        {
            // Superseded by a user reload or stop.
        }
        catch (Exception ex)
        {
            Logging.SaveLog(_tag, ex);
        }
        finally
        {
            if (lockAcquired)
            {
                _lifecycleLock.Release();
            }
            ReleaseOperationCts(recoveryCts);
        }
    }

    #region Private

    private async Task<bool> CoreStart(CoreConfigContext context)
    {
        var node = context.Node;
        var coreType = AppManager.Instance.GetCoreType(node, node.ConfigType);
        var coreInfo = CoreInfoManager.Instance.GetCoreInfo(coreType);

        var displayLog = node.ConfigType != EConfigType.Custom || node.DisplayLog;
        var proc = await RunProcess(coreInfo, Global.CoreConfigFileName, displayLog, true, context.IsTunEnabled);
        if (proc is null)
        {
            return false;
        }
        _processService = proc;
        return true;
    }

    private async Task<bool> CoreStartPreService(CoreConfigContext? preContext, bool requireMainProcess = true)
    {
        if (preContext is null)
        {
            return true;
        }

        if (requireMainProcess && _processService is not { HasExited: false })
        {
            await UpdateFunc(true, ResUI.FailedToRunCore);
            return false;
        }

        var preCoreType = preContext.Node?.CoreType ?? ECoreType.sing_box;
        var fileName = Utils.GetBinConfigPath(Global.CorePreConfigFileName);
        var result = await CoreConfigHandler.GenerateClientConfig(preContext, fileName);
        if (!result.Success)
        {
            // Previously this result was ignored, so a missing/invalid
            // configPre.json made Linux TUN fail without any actionable error.
            await UpdateFunc(true, result.Msg ?? ResUI.FailedGenDefaultConfiguration);
            return false;
        }

        var coreInfo = CoreInfoManager.Instance.GetCoreInfo(preCoreType);
        var proc = await RunProcess(coreInfo, Global.CorePreConfigFileName, true, true, preContext.IsTunEnabled);
        if (proc is null)
        {
            return false;
        }

        _processPreService = proc;
        return true;
    }

    private async Task UpdateFunc(bool notify, string msg)
    {
        await _updateFunc?.Invoke(notify, msg);
    }

    private async Task<bool> WaitForProxyPort(CoreConfigContext? preContext, CancellationToken cancellationToken)
    {
        if (preContext is null || !preContext.IsTunEnabled)
        {
            return true;
        }

        using var timeoutCts = new CancellationTokenSource(Global.LocalFetch);
        using var rootCts = CancellationTokenSource.CreateLinkedTokenSource(timeoutCts.Token, cancellationToken);
        var rootToken = rootCts.Token;

        var port = preContext.Node.Port;
        // SOCKS5 client greeting: VER=5, NMETHODS=2, METHODS=[0x00 (no auth), 0x02 (username/password)]
        ReadOnlyMemory<byte> greeting = new byte[] { 0x05, 0x02, 0x00, 0x02 };
        var buf = new byte[2];

        while (!rootToken.IsCancellationRequested)
        {
            if (_processService is not { HasExited: false })
            {
                Logging.SaveLog($"WaitForProxyPort aborted: main core exited before port {port} became ready.");
                return false;
            }

            using var tcp = new TcpClient();
            using var attemptCts = new CancellationTokenSource(TimeSpan.FromMilliseconds(100));
            using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(rootToken, attemptCts.Token);
            var linkedToken = linkedCts.Token;
            try
            {
                await tcp.ConnectAsync(Global.Loopback, port, linkedToken);
                var stream = tcp.GetStream();

                await stream.WriteAsync(greeting, linkedToken);

                var read = await stream.ReadAsync(buf.AsMemory(0, 2), linkedToken);

                // Server selection: VER=5, METHOD!=0xFF — SOCKS5 proxy is ready
                if (read == 2 && buf[0] == 0x05 && buf[1] != 0xFF)
                {
                    return true;
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (OperationCanceledException)
            {
                if (!timeoutCts.Token.IsCancellationRequested)
                {
                    continue;
                }
                Logging.SaveLog($"WaitForProxyPort Timeout waiting for proxy port {port} to be ready.");
                return false;
            }
            catch (SocketException ex) when (ex.SocketErrorCode == SocketError.ConnectionRefused)
            {
                // Connection refused, proxy not ready yet, wait 50ms before retrying
                try
                {
                    await Task.Delay(50, rootToken);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (OperationCanceledException)
                {
                    Logging.SaveLog($"WaitForProxyPort Timeout waiting for proxy port {port} to be ready.");
                    return false;
                }
            }
            catch
            {
                // Ignore other transient exceptions and continue
            }
        }

        cancellationToken.ThrowIfCancellationRequested();
        Logging.SaveLog($"WaitForProxyPort Timeout waiting for proxy port {port} to be ready.");
        return false;
    }

    #endregion Private

    #region Process

    /// <summary>
    ///     Decides whether a core launch must be elevated on non-Windows platforms.
    ///     The TUN state comes from the immutable <see cref="CoreConfigContext" /> snapshot that
    ///     generated the config, never from the live mutable config: the generated config and the
    ///     launch mode must always agree, even if TUN is toggled while a reload is in flight.
    /// </summary>
    public static bool ShouldRunAsSudo(bool isTunLaunch, ECoreType? coreType, bool isNonWindows)
    {
        return isTunLaunch
            && coreType is ECoreType.sing_box or ECoreType.mihomo or ECoreType.Xray
            && isNonWindows;
    }

    private async Task<ProcessService?> RunProcess(CoreInfo? coreInfo, string configPath, bool displayLog, bool mayNeedSudo, bool isTunLaunch = false)
    {
        var fileName = CoreInfoManager.Instance.GetCoreExecFile(coreInfo, out var msg);
        if (fileName.IsNullOrEmpty())
        {
            await UpdateFunc(mayNeedSudo, msg);
            return null;
        }

        try
        {
            if (mayNeedSudo
                && ShouldRunAsSudo(isTunLaunch, coreInfo.CoreType, Utils.IsNonWindows()))
            {
                _linuxSudo = true;
                await CoreAdminManager.Instance.Init(_config, _updateFunc);
                return await CoreAdminManager.Instance.RunProcessAsLinuxSudo(fileName, coreInfo, configPath);
            }

            return await RunProcessNormal(fileName, coreInfo, configPath, displayLog);
        }
        catch (Exception ex)
        {
            Logging.SaveLog(_tag, ex);
            await UpdateFunc(mayNeedSudo, ex.Message);
            return null;
        }
    }

    private async Task<ProcessService?> RunProcessNormal(string fileName, CoreInfo? coreInfo, string configPath, bool displayLog)
    {
        var environmentVars = new Dictionary<string, string>();
        foreach (var kv in coreInfo.Environment)
        {
            environmentVars[kv.Key] = string.Format(kv.Value, coreInfo.AbsolutePath ? Utils.GetBinConfigPath(configPath).AppendQuotes() : configPath);
        }

        var procService = new ProcessService(
            fileName: fileName,
            arguments: string.Format(coreInfo.Arguments, coreInfo.AbsolutePath ? Utils.GetBinConfigPath(configPath).AppendQuotes() : configPath),
            workingDirectory: Utils.GetBinConfigPath(),
            displayLog: displayLog,
            redirectInput: false,
            environmentVars: environmentVars,
            updateFunc: _updateFunc
        );

        await procService.StartAsync();

        await Task.Delay(100);

        if (procService is null or { HasExited: true })
        {
            throw new Exception(ResUI.FailedToRunCore);
        }
        AddProcessJob(procService.Handle);

        return procService;
    }

    private void AddProcessJob(nint processHandle)
    {
        if (Utils.IsWindows())
        {
            _processJob ??= new();
            try
            {
                _processJob?.AddProcess(processHandle);
            }
            catch { }
        }
    }

    #endregion Process
}
