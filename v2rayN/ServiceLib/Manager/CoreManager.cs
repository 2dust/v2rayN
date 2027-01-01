using CliWrap;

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
    private ProcessService? _tunProcess;
    private WindowsTunGuard? _windowsTunGuard;
    internal bool HasRunningTun => _tunProcess is { HasExited: false } && _processService is { HasExited: false };
    private ProcessService? _sudoProcess;
    private Func<bool, string, Task>? _updateFunc;
    private const string _tag = "CoreHandler";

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
    public async Task<bool> LoadCore(CoreConfigContext? mainContext, CoreConfigContext? preContext)
    {
        if (mainContext == null)
        {
            await UpdateFunc(false, ResUI.CheckServerSettings);
            return false;
        }

        var node = mainContext.Node;
        var tunContext = preContext ?? mainContext;
        var corePaths = new List<string>();
        var routes = new List<IPNetwork>();
        var dnsRoutes = new HashSet<IPAddress>();
        if (!await PrepareConfigs(mainContext, preContext, corePaths, routes, dnsRoutes))
        {
            return false;
        }

        await UpdateFunc(false, $"{node.GetSummary()}");
        await UpdateFunc(false, $"{Utils.GetRuntimeInfo()}");
        await UpdateFunc(false, string.Format(ResUI.StartService, DateTime.Now.ToString("yyyy/MM/dd HH:mm:ss")));

        WindowsTunGuard? windowsGuard = null;
        if (Utils.IsWindows() && ShouldGuardWindowsTun(tunContext))
        {
            windowsGuard = WindowsTunGuard.TryCreateStartup();
            if (windowsGuard == null)
            {
                return await GuardFailed("WFP");
            }
        }
        Guid? guard = tunContext.UseAutoRedirect ? Guid.NewGuid() : null;
        if (guard is { } id && !await CoreAdminManager.BeginTunRestart(id))
        {
            return await GuardFailed("nftables");
        }

        try
        {
            if (!await RestartCores(mainContext, preContext))
            {
                return false;
            }
            if (tunContext.IsTunEnabled)
            {
                var process = _processPreService ?? _processService!;
                var tun = tunContext.IsGeneratedTun ? await WaitForTun(tunContext, process, routes) : null;
                if ((tunContext.IsGeneratedTun && tun == null)
                    || process.HasExited || _processService is not { HasExited: false })
                {
                    await UpdateFunc(true, $"{ResUI.FailedToRunCore} (TUN)");
                    return false;
                }
                if (Utils.IsWindows() && windowsGuard != null)
                {
                    _windowsTunGuard = WindowsTunGuard.TryCreateActive(tun!, corePaths, tunContext.AppConfig.TunModeItem);
                    if (_windowsTunGuard == null)
                    {
                        return await GuardFailed("WFP");
                    }
                }
                if (guard is { } active && !await CoreAdminManager.FinishTunRestart(active, process, tunContext, dnsRoutes))
                {
                    return await GuardFailed("nftables");
                }
                guard = null;
                _tunProcess = process;
            }
        }
        finally
        {
            // Do not leave a proxy-only process or a failed adapter behind after a TUN launch.
            if (tunContext.IsTunEnabled && _tunProcess == null)
            {
                await CoreStop();
            }
            windowsGuard?.Dispose();
            if (guard is { } pending)
            {
                await CoreAdminManager.CancelTunRestart(pending);
            }
        }

        AppManager.Instance.RunningCoreType = tunContext.RunCoreType;
        await UpdateFunc(true, node.GetSummary());
        return true;

        async Task<bool> GuardFailed(string name)
        {
            await UpdateFunc(true, $"{ResUI.TbSettingsTunStrictRoute} ({name}): {ResUI.OperationFailed}");
            return false;
        }
    }

    private async Task<bool> PrepareConfigs(CoreConfigContext main, CoreConfigContext? pre,
        List<string> corePaths, List<IPNetwork> routes, HashSet<IPAddress> dnsRoutes)
    {
        if (!(pre ?? main).IsTunEnabled)
        {
            return await WriteConfig(main, Utils.GetBinConfigPath(Global.CoreConfigFileName));
        }

        var pending = new List<(string Source, string Target)>();
        List<(CoreConfigContext Context, string File)> configs = [(main, Global.CoreConfigFileName)];
        if (pre != null)
        {
            configs.Add((pre, Global.CorePreConfigFileName));
        }
        try
        {
            foreach (var (context, file) in configs)
            {
                var target = Utils.GetBinConfigPath(file);
                var source = Utils.GetBinConfigPath($"{Guid.NewGuid():N}-{file}");
                pending.Add((source, target));
                if (!await WriteConfig(context with { LinuxTunRoutes = routes, LinuxDnsRoutes = dnsRoutes }, source))
                {
                    return false;
                }

                var info = CoreInfoManager.Instance.GetCoreInfo(context.RunCoreType);
                var error = ResUI.CheckServerSettings;
                var path = info == null ? null : CoreInfoManager.Instance.GetCoreExecFile(info, out error);
                if (path.IsNullOrEmpty())
                {
                    await UpdateFunc(true, error);
                    return false;
                }
                if (!await CheckConfig(info, path, source))
                {
                    await UpdateFunc(true, $"{context.RunCoreType} ({file}): {ResUI.ConfigurationFormatIncorrect}");
                    return false;
                }
                corePaths.Add(path);
            }
            foreach (var (source, target) in pending)
            {
                File.Move(source, target, true);
            }
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or OperationCanceledException or Win32Exception)
        {
            Logging.SaveLog(_tag, ex);
            await UpdateFunc(true, ResUI.FailedGenDefaultConfiguration);
            return false;
        }
        finally
        {
            foreach (var (source, _) in pending)
            {
                try { File.Delete(source); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Logging.SaveLog(_tag, ex); }
            }
        }
    }

    private async Task<bool> WriteConfig(CoreConfigContext context, string path)
    {
        var result = await CoreConfigHandler.GenerateClientConfig(context, path);
        if (!result.Success)
        {
            await UpdateFunc(true, result.Msg ?? ResUI.FailedGenDefaultConfiguration);
        }
        return result.Success;
    }

    private static async Task<bool> CheckConfig(CoreInfo info, string path, string file)
    {
        string[] args = info.CoreType switch
        {
            ECoreType.Xray => ["run", "-test", "-c", file],
            ECoreType.sing_box => ["check", "-c", file],
            ECoreType.mihomo => ["-t", "-f", file, "-d", Utils.GetBinPath("")],
            _ => [],
        };
        // Other custom cores have no common validation command.
        if (args.Length == 0)
        {
            return true;
        }
        // Drain output without logging profile data.
        using var timeout = new CancellationTokenSource(Global.ProxyFetch);
        var result = await Cli.Wrap(path)
            .WithWorkingDirectory(Utils.GetBinConfigPath())
            .WithEnvironmentVariables(info.Environment)
            .WithArguments(args)
            .WithStandardOutputPipe(PipeTarget.ToStream(Stream.Null))
            .WithStandardErrorPipe(PipeTarget.ToStream(Stream.Null))
            .WithValidation(CommandResultValidation.None)
            .ExecuteAsync(timeout.Token);
        return result.IsSuccess;
    }

    public static bool ShouldGuardWindowsTun(CoreConfigContext context) => context.IsWindows && context.IsGeneratedTun
        && context.AppConfig.TunModeItem.AutoRoute;

    private async Task<bool> RestartCores(CoreConfigContext mainContext, CoreConfigContext? preContext)
    {
        var tunContext = preContext ?? mainContext;
        await CoreStop();
        await Task.Delay(100);

        if (Utils.IsWindows() && tunContext.IsTunEnabled)
        {
            await Task.Delay(100);
            await WindowsUtils.RemoveTunDevice();
        }

        if (!await CoreStart(mainContext))
        {
            return false;
        }

        if (preContext?.IsTunEnabled == true && !await WaitForProxyPort(preContext.Node.Port))
        {
            await UpdateFunc(true, $"{ResUI.FailedToRunCore} (SOCKS5 {Global.Loopback}:{preContext.Node.Port})");
            return false;
        }
        return await CoreStartPreService(preContext);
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

    public async Task CoreStop()
    {
        _tunProcess = null;
        try
        {
            // Stop the proxy before tearing down its TUN helper and routes.
            await StopCoreProcess(_processService);
            _processService = null;
            await StopCoreProcess(_processPreService);
            _processPreService = null;
        }
        finally
        {
            _windowsTunGuard?.Dispose();
            _windowsTunGuard = null;
        }
    }

    private async Task StopCoreProcess(ProcessService? process)
    {
        if (process == null)
        {
            return;
        }

        try
        {
            if (process == _sudoProcess)
            {
                _sudoProcess = null;
                await CoreAdminManager.Instance.KillProcessAsLinuxSudo();
            }
            await process.StopAsync();
        }
        catch (Exception ex)
        {
            Logging.SaveLog(_tag, ex);
        }
        finally
        {
            process.Dispose();
        }
    }

    #region Private

    private async Task<bool> CoreStart(CoreConfigContext context)
    {
        var coreInfo = CoreInfoManager.Instance.GetCoreInfo(context.RunCoreType);
        var displayLog = context.Node.ConfigType != EConfigType.Custom || context.Node.DisplayLog;
        _processService = await RunProcess(coreInfo, Global.CoreConfigFileName, displayLog, true, context.IsTunEnabled);
        return _processService != null;
    }

    private async Task<bool> CoreStartPreService(CoreConfigContext? preContext)
    {
        if (preContext is null)
        {
            return true;
        }

        if (_processService is not { HasExited: false })
        {
            await UpdateFunc(true, ResUI.FailedToRunCore);
            return false;
        }

        if (!preContext.IsTunEnabled && !await WriteConfig(preContext, Utils.GetBinConfigPath(Global.CorePreConfigFileName)))
        {
            return false;
        }
        var coreInfo = CoreInfoManager.Instance.GetCoreInfo(preContext.RunCoreType);
        _processPreService = await RunProcess(coreInfo, Global.CorePreConfigFileName, true, true, preContext.IsTunEnabled);
        return _processPreService != null;
    }

    private async Task UpdateFunc(bool notify, string msg)
    {
        await _updateFunc?.Invoke(notify, msg);
    }

    private static async Task<NetworkInterface?> WaitForTun(CoreConfigContext context, ProcessService process, List<IPNetwork> routes)
    {
        var address = context.AppConfig.TunModeItem.IPv4Address.NullIfEmpty() ?? Global.TunIPv4Address[0];
        if (!IPAddress.TryParse(address.Split('/')[0], out var expected))
        {
            return null;
        }
        var name = context.RunCoreType == ECoreType.sing_box ? "singbox_tun" : "xray_tun";
        using var timeout = new CancellationTokenSource(Global.ProxyFetch);
        while (!process.HasExited && !timeout.IsCancellationRequested)
        {
            try
            {
                // macOS assigns the utun number. A stale interface name alone is not sufficient.
                var tun = NetworkInterface.GetAllNetworkInterfaces().FirstOrDefault(n =>
                    (context.IsMacOS ? n.Name.StartsWith("utun", StringComparison.Ordinal) : n.Name == name)
                    && n.OperationalStatus is OperationalStatus.Up or OperationalStatus.Unknown
                    && n.GetIPProperties().UnicastAddresses.Any(a => a.Address.Equals(expected))
                    && (!Utils.IsWindows() || !ShouldGuardWindowsTun(context) || WindowsTunGuard.HasRoutes(n, context)));
                if (tun != null && (routes.Count == 0 || HasLinuxXrayRoutes(name, routes)))
                {
                    return tun;
                }
            }
            catch (NetworkInformationException)
            {
                // The interface can disappear between enumeration and address lookup.
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Logging.SaveLog(nameof(WaitForTun), ex);
                return null;
            }
            await Task.Delay(100);
        }
        return null;
    }

    private static bool HasLinuxXrayRoutes(string name, List<IPNetwork> expected)
    {
        // The adapter gets its address before Xray installs routes. Check the actual prefixes,
        // including the smaller ranges left after subtracting explicit exclusions.
        var installed = new HashSet<IPNetwork>();
        foreach (var line in File.ReadLines("/proc/net/route"))
        {
            if (!line.StartsWith(name + "\t", StringComparison.Ordinal))
            {
                continue;
            }

            // Linux prints IPv4 addresses and masks as native-endian hexadecimal integers.
            var fields = line.Split('\t');
            var address = new IPAddress(BitConverter.GetBytes(Convert.ToUInt32(fields[1], 16)));
            var prefix = System.Numerics.BitOperations.PopCount(Convert.ToUInt32(fields[7], 16));
            installed.Add(new IPNetwork(address, prefix));
        }
        if (expected.Any(n => n.BaseAddress.AddressFamily == AddressFamily.InterNetworkV6))
        {
            foreach (var line in File.ReadLines("/proc/net/ipv6_route"))
            {
                if (line.EndsWith(" " + name, StringComparison.Ordinal))
                {
                    var address = new IPAddress(Convert.FromHexString(line.AsSpan(0, 32)));
                    installed.Add(new IPNetwork(address, Convert.ToInt32(line[33..35], 16)));
                }
            }
        }
        return expected.All(installed.Contains);
    }

    private static async Task<bool> WaitForProxyPort(int port)
    {
        if (port is < 1 or > 65535)
        {
            return false;
        }

        using var rootCts = new CancellationTokenSource(Global.LocalFetch);
        var rootToken = rootCts.Token;

        // SOCKS5 client greeting: VER=5, NMETHODS=1, METHOD=0x00 (no auth)
        ReadOnlyMemory<byte> greeting = new byte[] { 0x05, 0x01, 0x00 };
        var buf = new byte[2];

        while (!rootToken.IsCancellationRequested)
        {
            using var tcp = new TcpClient();
            try
            {
                await tcp.ConnectAsync(Global.Loopback, port, rootToken);
                var stream = tcp.GetStream();
                await stream.WriteAsync(greeting, rootToken);
                await stream.ReadExactlyAsync(buf, rootToken);
                return buf is [0x05, 0x00];
            }
            catch (SocketException ex) when (ex.SocketErrorCode == SocketError.ConnectionRefused)
            {
                // Connection refused, proxy not ready yet, wait 50ms before retrying
                try
                {
                    await Task.Delay(50, rootToken);
                }
                catch (OperationCanceledException)
                {
                    Logging.SaveLog($"WaitForProxyPort Timeout waiting for proxy port {port} to be ready.");
                    return false;
                }
            }
            catch (Exception ex) when (ex is OperationCanceledException or SocketException or IOException)
            {
                Logging.SaveLog(_tag, ex);
                return false;
            }
        }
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
                await CoreAdminManager.Instance.Init(_config, _updateFunc);
                _sudoProcess = await CoreAdminManager.Instance.RunProcessAsLinuxSudo(fileName, coreInfo, configPath);
                return _sudoProcess;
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

        if (procService.HasExited)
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
