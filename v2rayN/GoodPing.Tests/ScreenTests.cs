using Avalonia;
using Avalonia.Headless;
using Avalonia.Threading;

namespace GoodPing.Tests;

/// <summary>Draws every screen. With GOODPING_SCREENS set to a folder, the pictures are kept there.</summary>
public class ScreenTests
{
    public static AppBuilder BuildAvaloniaApp()
    {
        return AppBuilder.Configure<App>().UseSkia().UseHarfBuzz()
            .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false });
    }

    [Test]
    public async Task DrawsTheScreens()
    {
        await using var session = HeadlessUnitTestSession.StartNew(typeof(ScreenTests));
        await session.Dispatch(async () =>
        {
            var api = new FakeApi();
            var connection = new FakeConnection();
            var updater = new FakeUpdater();
            var now = Samples.Now;
            var model = new AppModel(Samples.NewSettings(), api, connection, updater, () => now) { IsAdmin = () => true };
            var window = new MainWindow { DataContext = model };
            window.Show();
            Draw(window, "1-login");

            api.Error = ApiError.UnknownUser;
            model.LoginText = "ali4821@goodping.com";
            await model.Login();
            Draw(window, "2-login-error");

            api.Error = null;
            await model.Login();
            Draw(window, "3-home");
            foreach (var (name, ping) in new[] { ("🌐 VIP-A1", 86), ("🌐 VIP-A2", 91), ("⚡ VIP-A3", 143), ("🇳🇱 VIP-Secure-Netherlands", 1204), ("Nim1 نیم مصرف", 118), ("Nim2 نیم مصرف", 127) })
            {
                connection.Pings[name] = ping;
            }
            connection.PingWait = new TaskCompletionSource();
            var testing = model.TestAll();
            Draw(window, "3-testing");
            connection.PingWait.SetResult();
            await testing;
            Draw(window, "3-tested");

            connection.Wait = new TaskCompletionSource();
            model.PickTab(true);
            var connecting = model.ConnectAsync();
            Draw(window, "4-connecting");
            connection.Wait.SetResult();
            await connecting;
            Draw(window, "5-connected");

            model.OpenSettings();
            Draw(window, "6-settings");
            model.OpenHome();
            model.AskLogout();
            Draw(window, "7-logout");
            model.ClosePopup();

            model.Disconnect();
            model.PickTab(false);
            connection.Error = ConnectError.Server;
            await model.ConnectAsync();
            window.Height = 600;
            Draw(window, "8-error-low");
            window.Height = MainWindow.FullHeight;

            now = now.AddDays(20);
            await model.Tick();
            Draw(window, "9-renew");

            now = Samples.Now;
            api.Answer = Samples.Answer(totalGiga: 0, days: 0);
            await model.Refresh();
            model.OpenSettings();
            Draw(window, "10-unlimited");

            model.OpenHome();
            api.Answer = Samples.Answer(banned: true);
            await model.Refresh();
            Draw(window, "11-banned");

            api.Answer = Samples.Answer(version: "1.1");
            await model.Refresh();
            Draw(window, "12-update");
            model.PostponeUpdate();
            model.OpenSettings();
            Draw(window, "13-postponed");
            model.OpenHome();

            api.Answer = Samples.Answer(version: "2.0", required: true);
            await model.Refresh();
            Draw(window, "14-required");
            updater.Wait = new TaskCompletionSource();
            var updating = model.InstallUpdate();
            await Task.Delay(50);
            Draw(window, "15-updating");
            updater.Error = new InvalidDataException();
            updater.Wait.SetResult();
            await updating;
            Draw(window, "16-update-failed");
            window.Close();
            return true;
        }, CancellationToken.None);
    }

    private static void Draw(MainWindow window, string name)
    {
        Dispatcher.UIThread.RunJobs();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        using var picture = window.CaptureRenderedFrame() ?? throw new InvalidOperationException("nothing was drawn");
        if (Environment.GetEnvironmentVariable("GOODPING_SCREENS") is { Length: > 0 } folder)
        {
            Directory.CreateDirectory(folder);
            picture.Save(Path.Combine(folder, name + ".png"));
        }
    }
}
