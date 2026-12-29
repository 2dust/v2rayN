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
        // The output is left alone: reading it takes two threads of the pool for every core, and what
        // else the app does waits for them. The pings of ten servers then measured the pool.
        var info = new ProcessStartInfo(path, arguments)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            WorkingDirectory = Path.GetDirectoryName(path),
        };
        info.Environment["XRAY_LOCATION_ASSET"] = Path.GetDirectoryName(path);

        var process = new Process { StartInfo = info, EnableRaisingEvents = true };
        var core = new Core(process);
        process.Exited += (_, _) => core.Exited?.Invoke();
        process.Start();
        if (OperatingSystem.IsWindows())
        {
            _job.Value?.AddProcess(process.Handle);
        }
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
