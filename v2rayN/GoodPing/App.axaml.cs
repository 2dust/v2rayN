using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Platform;
using Avalonia.Threading;

namespace GoodPing;

public sealed partial class App : Application
{
    private FileSystemWatcher? _showWatcher;
    private TrayIcon? _tray;

    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            Run(desktop);
        }
        base.OnFrameworkInitializationCompleted();
    }

    private void Run(IClassicDesktopStyleApplicationLifetime desktop)
    {
        var settings = Settings.Load(Settings.DefaultFolder);
        var connection = new Connection(Path.Combine(AppContext.BaseDirectory, "bin"), settings);
        var updater = new Updater(Path.Combine(Settings.DefaultFolder, "update"));
        updater.CleanUp();
        var model = new AppModel(settings, Api.Create(), connection, updater)
        {
            Quit = () => desktop.Shutdown(),
            RestartAsAdmin = () =>
            {
                if (!Program.RestartAsAdmin())
                {
                    return false;
                }
                desktop.Shutdown();
                return true;
            },
        };
        var window = new MainWindow { DataContext = model };

        connection.Dropped += () => Dispatcher.UIThread.Post(model.OnDropped);
        model.NeedsAttention += window.BringUp;
        // Whatever ends the app, Windows gets its own settings back.
        desktop.Exit += (_, _) =>
        {
            _tray?.Dispose();
            connection.Finish();
        };
        desktop.ShutdownRequested += (_, _) => connection.Stop();

        _showWatcher = Instance.OnShow(() => Dispatcher.UIThread.Post(window.BringUp));
        AddTray(desktop, model, window);

        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(15) };
        timer.Tick += async (_, _) => await model.Tick();
        timer.Start();

        desktop.ShutdownMode = ShutdownMode.OnMainWindowClose;
        desktop.MainWindow = window;
        _ = model.Start(desktop.Args?.Contains(Program.ConnectArgument) == true);
    }

    private void AddTray(IClassicDesktopStyleApplicationLifetime desktop, AppModel model, MainWindow window)
    {
        var open = new NativeMenuItem("باز کردن");
        open.Click += (_, _) => window.BringUp();
        var toggle = new NativeMenuItem();
        toggle.Click += (_, _) => model.Toggle();
        var quit = new NativeMenuItem("بستن برنامه");
        quit.Click += (_, _) => desktop.Shutdown();

        void Show()
        {
            toggle.Header = model.DialAction;
            toggle.IsEnabled = !model.IsLogin;
        }
        model.PropertyChanged += (_, _) => Show();
        Show();

        _tray = new TrayIcon
        {
            Icon = new WindowIcon(AssetLoader.Open(new Uri("avares://GoodPingVPN/Assets/app.ico"))),
            ToolTipText = "GoodPing VPN",
            Menu = new NativeMenu { open, toggle, new NativeMenuItemSeparator(), quit },
        };
        _tray.Clicked += (_, _) => window.BringUp();
    }
}
