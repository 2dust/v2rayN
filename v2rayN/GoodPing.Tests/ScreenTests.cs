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
            var now = Samples.Now;
            var model = new AppModel(Samples.NewSettings(), api, connection, () => now) { IsAdmin = () => true };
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
