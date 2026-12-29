using Avalonia;

namespace GoodPing;

internal static class Program
{
    /// <summary>Connect at once. It comes with the start as an administrator.</summary>
    public const string ConnectArgument = "--connect";

    [STAThread]
    public static void Main(string[] args)
    {
        var connect = args.Contains(ConnectArgument);
        using var instance = Instance.Take(connect ? TimeSpan.FromSeconds(20) : TimeSpan.Zero);
        if (instance is null)
        {
            Instance.ShowOther();
            return;
        }
        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    public static AppBuilder BuildAvaloniaApp()
    {
        return AppBuilder.Configure<App>().UsePlatformDetect();
    }

    /// <summary>False when the user refuses. When it is true, this run has to end.</summary>
    public static bool RestartAsAdmin()
    {
        try
        {
            using var process = Process.Start(new ProcessStartInfo(Environment.ProcessPath!, ConnectArgument)
            {
                UseShellExecute = true,
                Verb = "runas",
            });
            return process is not null;
        }
        catch (System.ComponentModel.Win32Exception)
        {
            return false;
        }
    }
}

/// <summary>One run of the app at a time. A second one only brings up the window of the first.</summary>
internal sealed class Instance : IDisposable
{
    // Files, as they also work between a run as an administrator and one without.
    private static readonly string _lockFile = Path.Combine(Settings.DefaultFolder, "running");
    private const string ShowFile = "show";

    private readonly FileStream _lock;

    private Instance(FileStream file)
    {
        _lock = file;
    }

    /// <summary>Null when the app runs already, and goes on running for the given time.</summary>
    public static Instance? Take(TimeSpan wait)
    {
        Directory.CreateDirectory(Settings.DefaultFolder);
        var clock = Stopwatch.StartNew();
        while (true)
        {
            try
            {
                return new Instance(new FileStream(_lockFile, FileMode.Create, FileAccess.Write, FileShare.None));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                if (clock.Elapsed >= wait)
                {
                    return null;
                }
                Thread.Sleep(100);
            }
        }
    }

    public static void ShowOther()
    {
        File.WriteAllText(Path.Combine(Settings.DefaultFolder, ShowFile), DateTime.UtcNow.Ticks.ToString(CultureInfo.InvariantCulture));
    }

    public static FileSystemWatcher OnShow(Action show)
    {
        var watcher = new FileSystemWatcher(Settings.DefaultFolder, ShowFile);
        watcher.Created += (_, _) => show();
        watcher.Changed += (_, _) => show();
        watcher.EnableRaisingEvents = true;
        return watcher;
    }

    public void Dispose()
    {
        _lock.Dispose();
    }
}
