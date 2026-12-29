using ServiceLib.Services;

namespace GoodPing;

/// <summary>A running Xray or sing-box. It ends with the app, however the app ends.</summary>
internal sealed class Core : IDisposable
{
    private static readonly Lazy<WindowsJobService?> _job = new(() => OperatingSystem.IsWindows() ? new WindowsJobService() : null);

    private readonly Process _process;

    public event Action? Exited;

    public bool IsRunning
    {
        get
        {
            try
            {
                return !_process.HasExited;
            }
            catch (InvalidOperationException)
            {
                return false;
            }
        }
    }

    private Core(Process process)
    {
        _process = process;
    }

    public static Core Start(string path, string arguments, string config)
    {
        var info = new ProcessStartInfo(path, arguments)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            WorkingDirectory = Path.GetDirectoryName(path),
        };
        info.Environment["XRAY_LOCATION_ASSET"] = Path.GetDirectoryName(path);

        var process = new Process { StartInfo = info, EnableRaisingEvents = true };
        var core = new Core(process);
        process.Exited += (_, _) => core.Exited?.Invoke();
        process.OutputDataReceived += (_, e) => Trace.WriteLine(e.Data);
        process.ErrorDataReceived += (_, e) => Trace.WriteLine(e.Data);
        process.Start();
        if (OperatingSystem.IsWindows())
        {
            _job.Value?.AddProcess(process.Handle);
        }
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        try
        {
            using var stdin = process.StandardInput.BaseStream;
            stdin.Write(Encoding.UTF8.GetBytes(config));
        }
        catch (IOException)
        {
            // It ended at once, and IsRunning says so.
        }
        return core;
    }

    public void Dispose()
    {
        Exited = null;
        try
        {
            _process.Kill();
            _process.WaitForExit(3000);
        }
        catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            // It has ended already.
        }
        _process.Dispose();
    }
}
