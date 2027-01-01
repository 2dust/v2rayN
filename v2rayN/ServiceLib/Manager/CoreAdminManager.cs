using CliWrap;
using CliWrap.Buffered;

namespace ServiceLib.Manager;

public class CoreAdminManager
{
    private static readonly Lazy<CoreAdminManager> _instance = new(() => new());
    public static CoreAdminManager Instance => _instance.Value;
    private Config _config;
    private Func<bool, string, Task>? _updateFunc;
    private readonly Lock _pidLock = new();
    private readonly List<int> _linuxSudoPids = [];
    private const string _tag = "CoreAdminHandler";

    public async Task Init(Config config, Func<bool, string, Task> updateFunc)
    {
        if (_config != null)
        {
            return;
        }
        _config = config;
        _updateFunc = updateFunc;

        await Task.CompletedTask;
    }

    private async Task UpdateFunc(bool notify, string msg)
    {
        await _updateFunc?.Invoke(notify, msg);
    }

    public async Task<ProcessService?> RunProcessAsLinuxSudo(string fileName, CoreInfo coreInfo, string configPath)
    {
        StringBuilder sb = new();
        sb.AppendLine("#!/bin/bash");
        var cmdLine = $"{fileName.AppendQuotes()} {string.Format(coreInfo.Arguments, Utils.GetBinConfigPath(configPath).AppendQuotes())}";

        // Passing environment variables to the sudo command, here it only xray or sing-box.
        if (coreInfo.Environment.Count > 0)
        {
            var envArgs = string.Join(" ", coreInfo.Environment.Where(kv => kv.Value.IsNotEmpty()).Select(kv => $"{kv.Key}={kv.Value.AppendQuotes()}"));
            sb.AppendLine($"exec sudo -S -- env {envArgs} {cmdLine}");
        }
        else
        {
            sb.AppendLine($"exec sudo -S -- {cmdLine}");
        }

        var shFilePath = await FileUtils.CreateLinuxShellFile("run_as_sudo.sh", sb.ToString(), true);

        var procService = new ProcessService(
            fileName: shFilePath,
            arguments: "",
            workingDirectory: Utils.GetBinConfigPath(),
            displayLog: true,
            redirectInput: true,
            environmentVars: null,
            updateFunc: _updateFunc
        );

        await procService.StartAsync(AppManager.Instance.LinuxSudoPwd);

        for (var i = 0; i < 5 && !procService.HasExited; i++)
        {
            await Task.Delay(50);
        }

        if (procService is null or { HasExited: true })
        {
            procService?.Dispose();
            throw new Exception(ResUI.FailedToRunCore);
        }
        lock (_pidLock)
        {
            _linuxSudoPids.Add(procService.Id);
        }

        return procService;
    }

    public async Task KillProcessAsLinuxSudo()
    {
        List<int> pidsToKill;
        lock (_pidLock)
        {
            if (_linuxSudoPids.Count == 0)
            {
                return;
            }
            pidsToKill = [.. _linuxSudoPids];
            _linuxSudoPids.Clear();
        }

        var alivePids = pidsToKill.Where(IsProcessAlive).ToList();
        if (alivePids.Count == 0)
        {
            return;
        }

        try
        {
            var shellFileName = Utils.IsMacOS() ? Global.KillAsSudoOSXShellFileName : Global.KillAsSudoLinuxShellFileName;
            var shFilePath = await FileUtils.CreateLinuxShellFile("kill_as_sudo.sh", EmbedUtils.GetEmbedText(shellFileName), true);
            if (shFilePath.Contains(' '))
            {
                shFilePath = shFilePath.AppendQuotes();
            }
            foreach (var pid in alivePids)
            {
                var arg = new List<string>() { "-c", $"sudo -S {shFilePath} {pid}" };
                var result = await Cli.Wrap(Global.LinuxBash)
                    .WithArguments(arg)
                    .WithStandardInputPipe(PipeSource.FromString(AppManager.Instance.LinuxSudoPwd))
                    .ExecuteBufferedAsync();

                await UpdateFunc(false, result.StandardOutput.ToString());
            }
        }
        catch (Exception ex)
        {
            Logging.SaveLog(_tag, ex);
        }
    }

    private static bool IsProcessAlive(int pid)
    {
        try
        {
            using var proc = Process.GetProcessById(pid);
            return !proc.HasExited;
        }
        catch (ArgumentException)
        {
            return false;
        }
        catch
        {
            // Conservative fallback (e.g. permission denied reading a root process): assume alive.
            return true;
        }
    }
}
