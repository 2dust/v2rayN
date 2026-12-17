using v2rayN.Desktop.Common;
using v2rayN.Desktop.Manager;

namespace v2rayN.Desktop;

internal class Program
{
    public static EventWaitHandle ProgramStarted;
    private static Mutex? _instanceMutex;

    // Initialization code. Don't use any Avalonia, third-party APIs or any
    // SynchronizationContext-reliant code before AppMain is called: things aren't initialized
    // yet and stuff might break.
    [STAThread]
    public static void Main(string[] args)
    {
        IDisposable? exitRegistration = null;
        try
        {
            if (OnStartup(args) == false)
            {
                Environment.Exit(0);
                return;
            }

            exitRegistration = AppManager.Instance.RegisterTerminationHandlers(
                requestAppShutdown: RequestDesktopShutdown,
                forceExit: Environment.Exit,
                registerPosixSignals: true);

            BuildAvaloniaApp()
                .StartWithClassicDesktopLifetime(args);
        }
        catch (Exception ex)
        {
            // Last line of defense: an unhandled exception raised before the dispatcher
            // unhandled-exception handler is active aborts the process without any trace
            // in the app log (observed on macOS when relaunching right after wake).
            try
            {
                Logging.SaveLog("Unhandled exception during startup or shutdown", ex);
            }
            catch
            {
                // Ignore logging failures
            }
        }
        finally
        {
            if (exitRegistration != null)
            {
                AppManager.Instance.WaitForExitCleanup();
                exitRegistration.Dispose();
            }
        }
    }

    private static void RequestDesktopShutdown()
    {
        try
        {
            AppManager.Instance.Shutdown(true);
            if (Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
            {
                Dispatcher.UIThread.Post(() => desktop.Shutdown());
            }
        }
        catch (Exception ex)
        {
            Logging.SaveLog("RequestDesktopShutdown", ex);
        }
    }

    private static bool OnStartup(string[]? Args)
    {
        if (Utils.IsWindows())
        {
            var exePathKey = Utils.GetMd5(Utils.GetExePath());
            var rebootas = (Args ?? []).Any(t => t == Global.RebootAs);
            ProgramStarted = new EventWaitHandle(false, EventResetMode.AutoReset, exePathKey, out var bCreatedNew);
            if (!rebootas && !bCreatedNew)
            {
                ProgramStarted.Set();
                return false;
            }
        }
        else
        {
            // Keep the named mutex alive for the process lifetime. Discarding the handle lets
            // the runtime finalize it, so the next launch sees no running instance.
            _instanceMutex = new Mutex(true, "v2rayN", out var bOnlyOneInstance);
            if (!bOnlyOneInstance)
            {
                return false;
            }
        }

        if (!AppManager.Instance.InitApp())
        {
            return false;
        }

        AppManager.Instance.WindowDialog = new WindowDialog();
        return true;
    }

    // Avalonia configuration, don't remove; also used by visual designer.
    public static AppBuilder BuildAvaloniaApp()
    {
        var builder = AppBuilder.Configure<App>()
           .UsePlatformDetect()
           //.WithInterFont()
           .WithFontByDefault()
#if DEBUG
           .WithDeveloperTools()
#endif
           .LogToTrace()
           .UseReactiveUI(_ => { });

        if (OperatingSystem.IsMacOS())
        {
            var showInDock = Design.IsDesignMode || ConfigTextHandler.Config.UiItem.MacOSShowInDock;
            builder = builder.With(new MacOSPlatformOptions { ShowInDock = showInDock });
        }

        return builder;
    }
}
