using System.Net.Http;

namespace GoodPing.Tests;

public class ModelTests
{
    private readonly FakeApi _api = new();
    private readonly FakeConnection _connection = new();
    private readonly FakeUpdater _updater = new();
    private readonly Settings _settings = Samples.NewSettings();
    private DateTimeOffset _now = Samples.Now;
    private bool _isAdmin = true;
    private int _restarts;
    private bool _hasQuit;

    private AppModel NewModel()
    {
        return new AppModel(_settings, _api, _connection, _updater, () => _now)
        {
            IsAdmin = () => _isAdmin,
            Quit = () => _hasQuit = true,
            RestartAsAdmin = () =>
            {
                _restarts++;
                return true;
            },
        };
    }

    private async Task<AppModel> LoggedIn()
    {
        var model = NewModel();
        model.LoginText = "ali4821";
        await model.Login();
        return model;
    }

    [Test]
    public async Task LogsInAndOut()
    {
        var model = await LoggedIn();
        await Assert.That(model.Page).IsEqualTo(Page.Home);
        await Assert.That(model.Servers.Count).IsEqualTo(6);
        await Assert.That(model.Servers[1].Label).IsEqualTo("🌐 VIP-A2");
        model.PickTab(true);
        await Assert.That(model.Servers.Count).IsEqualTo(2);

        await model.ConnectAsync();
        await Assert.That(model.IsOn).IsTrue();
        model.AskLogout();
        await Assert.That(model.Popup).IsEqualTo(Popup.Logout);
        model.Logout();
        await Assert.That(model.Page).IsEqualTo(Page.Login);
        await Assert.That(model.IsOff).IsTrue();
        await Assert.That(_connection.Log[^1]).IsEqualTo("stop");
        await Assert.That(_settings.LoadAccount()).IsNull();
    }

    [Test]
    public async Task SaysWhyLoginFails()
    {
        var model = NewModel();
        await model.Login();
        await Assert.That(model.LoginError).IsEqualTo("ایمیل را وارد کنید");
        _api.Error = ApiError.UnknownUser;
        model.LoginText = "nobody";
        await model.Login();
        await Assert.That(model.LoginError).IsEqualTo("این ایمیل پیدا نشد");
        await Assert.That(model.IsLogin).IsTrue();
    }

    [Test]
    public async Task OpensTheLastAccountWithoutTheApi()
    {
        await LoggedIn();
        _api.Error = ApiError.Unreachable;
        var model = NewModel();
        await model.Start(false);
        await Assert.That(model.IsHome).IsTrue();
        await model.ConnectAsync();
        await Assert.That(model.IsOn).IsTrue();
    }

    [Test]
    public async Task GivesTheProxyBackAfterACrash()
    {
        _settings.ProxyIsSet = true;
        await NewModel().Start(false);
        await Assert.That(string.Join(",", _connection.Log)).IsEqualTo("stop");
    }

    [Test]
    public async Task ConnectsWithTheChosenServerAndMode()
    {
        var model = await LoggedIn();
        await model.ConnectAsync();
        await Assert.That(_connection.Log[^1]).IsEqualTo("start vip proxy");
        await Assert.That(model.Hint).IsEqualTo("🌐 VIP-A1، برای قطع بزنید");

        model.SystemProxy = false;
        await Assert.That(model.IsOff).IsTrue();
        await Assert.That(model.HasError).IsTrue();

        model.Tun = true;
        model.PickTab(true);
        await model.ConnectAsync();
        await Assert.That(_connection.Log[^1]).IsEqualTo("start nim tun");
        model.SystemProxy = true;
        await Assert.That(_connection.Log[^1]).IsEqualTo("proxy on");
        await Assert.That(model.IsOn).IsTrue();
    }

    [Test]
    public async Task ReconnectsOnAnotherServer()
    {
        var model = await LoggedIn();
        await model.ConnectAsync();
        _connection.Log.Clear();
        model.PickServer(model.Servers[0]);
        await Assert.That(_connection.Log.Count).IsEqualTo(0);
        model.PickServer(model.Servers[3]);
        await Eventually(() => model.IsOn);
        await Assert.That(string.Join(",", _connection.Log)).IsEqualTo("stop,start vip proxy");
        await Assert.That(model.Hint).Contains("VIP-Secure");
    }

    [Test]
    public async Task TestsEveryServerAtOnce()
    {
        var model = await LoggedIn();
        _connection.Pings["🌐 VIP-A1"] = 85;
        _connection.Pings["Nim1 نیم مصرف"] = 140;
        _connection.PingWait = new TaskCompletionSource();
        var testing = model.TestAll();
        await Assert.That(model.IsTesting && model.Servers.All(t => t.IsTesting)).IsTrue();
        _connection.PingWait.SetResult();
        await testing;
        await Assert.That(model.IsTesting || model.Servers.Any(t => t.IsTesting)).IsFalse();
        await Assert.That(model.Servers[0].Ping).IsEqualTo("85 ms");
        await Assert.That(model.Servers[1].IsSilent).IsTrue();
        model.PickTab(true);
        await Assert.That(model.Servers[0].Ping).IsEqualTo("140 ms");

        // A refresh keeps them, as long as the servers are the same.
        await model.Refresh();
        await Assert.That(model.Servers[0].Ping).IsEqualTo("140 ms");
        await Assert.That(model.Servers[0].IsPicked).IsTrue();
    }

    [Test]
    public async Task LogoutEndsTheTest()
    {
        var model = await LoggedIn();
        _connection.PingWait = new TaskCompletionSource();
        var testing = model.TestAll();
        model.Logout();
        await testing;
        await Assert.That(model.IsTesting).IsFalse();
        await Assert.That(model.Servers.Count).IsEqualTo(0);
    }

    [Test]
    public async Task CancelsWhileConnecting()
    {
        var model = await LoggedIn();
        _connection.Wait = new TaskCompletionSource();
        var connecting = model.ConnectAsync();
        await Assert.That(model.IsConnecting).IsTrue();
        model.Toggle();
        await connecting;
        await Assert.That(model.IsOff).IsTrue();
        await Assert.That(model.HasError).IsFalse();
    }

    [Test]
    public async Task SaysThatAServerIsSilent()
    {
        var model = await LoggedIn();
        _connection.Error = ConnectError.Server;
        await model.ConnectAsync();
        await Assert.That(model.IsOff && model.HasError).IsTrue();
        await Assert.That(model.Hint).Contains("جواب نمی‌دهد");
    }

    [Test]
    public async Task TunAsksForAnAdministrator()
    {
        _isAdmin = false;
        var model = await LoggedIn();
        await model.ConnectAsync();
        await Assert.That(_restarts).IsEqualTo(0);
        model.Tun = true;
        await Eventually(() => _restarts == 1);
        await Assert.That(model.IsOff).IsTrue();
    }

    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task DisconnectsAtTheEnd(bool time)
    {
        var model = await LoggedIn();
        await model.ConnectAsync();
        var attention = 0;
        model.NeedsAttention += () => attention++;
        if (time)
        {
            // Even when the API can't be reached.
            _api.Error = ApiError.Unreachable;
            _now = _now.AddDays(18);
        }
        else
        {
            _api.Answer = Samples.Answer(usedGiga: 100);
            _now = _now.AddMinutes(6);
        }
        await model.Tick();
        await Assert.That(model.IsOff).IsTrue();
        await Assert.That(model.Popup).IsEqualTo(Popup.Renew);
        await Assert.That(model.SupportTitle).Contains(time ? "زمان" : "حجم");
        await Assert.That(attention).IsEqualTo(1);

        // Closed once, it stays away until the user wants to connect.
        model.ClosePopup();
        await model.Tick();
        await Assert.That(model.Popup).IsEqualTo(Popup.None);
        await model.ConnectAsync();
        await Assert.That(model.Popup).IsEqualTo(Popup.Renew);
        await Assert.That(model.IsOff).IsTrue();

        // Renewed: the next try works.
        _api.Error = null;
        _api.Answer = Samples.Answer(usedGiga: 0, days: 50);
        await model.ConnectAsync();
        await Assert.That(model.IsOn).IsTrue();
        await Assert.That(model.Popup).IsEqualTo(Popup.None);
    }

    [Test]
    public async Task DisconnectsABannedAccount()
    {
        var model = await LoggedIn();
        await model.ConnectAsync();
        var attention = 0;
        model.NeedsAttention += () => attention++;
        _api.Answer = Samples.Answer(banned: true);
        await model.Refresh();
        await Assert.That(model.IsOff).IsTrue();
        await Assert.That(model.Popup).IsEqualTo(Popup.Banned);
        await Assert.That(model.SupportTitle).Contains("مسدود");
        await Assert.That(model.SupportId).IsEqualTo("@goodpiing");
        await Assert.That(attention).IsEqualTo(1);

        // Closed, and back with the next try. The same after a login.
        model.ClosePopup();
        await model.ConnectAsync();
        await Assert.That(model.Popup).IsEqualTo(Popup.Banned);
        await Assert.That((await LoggedIn()).Popup).IsEqualTo(Popup.Banned);

        _api.Answer = Samples.Answer();
        await model.Refresh();
        await Assert.That(model.Popup).IsEqualTo(Popup.None);
        await model.ConnectAsync();
        await Assert.That(model.IsOn).IsTrue();
    }

    [Test]
    public async Task OffersAnUpdate()
    {
        var model = await LoggedIn();
        await model.ConnectAsync();
        await Assert.That(model.HasUpdate).IsFalse();
        _api.Answer = Samples.Answer(version: "1.1");
        await model.Refresh();
        await Assert.That(model.Popup).IsEqualTo(Popup.Update);
        await Assert.That(model.IsOn && model.MayPostpone).IsTrue();

        model.PostponeUpdate();
        await model.Refresh();
        await Assert.That(model.Popup).IsEqualTo(Popup.None);
        await Assert.That(model.UpdateOffer).IsEqualTo("آپدیت به v1.1");
        model.OfferUpdate();
        await Assert.That(model.Popup).IsEqualTo(Popup.Update);

        await model.InstallUpdate();
        await Assert.That(string.Join(",", _updater.Log)).IsEqualTo("download https://dl.example/setup.exe,install setup.exe");
        await Assert.That(_hasQuit).IsTrue();
    }

    [Test]
    public async Task ARequiredUpdateStopsTheApp()
    {
        var model = await LoggedIn();
        await model.ConnectAsync();
        _api.Answer = Samples.Answer(version: "2.0", required: true);
        await model.Refresh();
        await Assert.That(model.IsOff && !model.MayPostpone).IsTrue();
        model.PostponeUpdate();
        model.ClosePopup();
        await model.ConnectAsync();
        await Assert.That(model.IsOff).IsTrue();
        await Assert.That(model.Popup).IsEqualTo(Popup.Update);

        // Without the API as well, once it has been said.
        _api.Error = ApiError.Unreachable;
        model = NewModel();
        await model.Start(true);
        await Assert.That(model.IsOff).IsTrue();
        await Assert.That(model.Popup).IsEqualTo(Popup.Update);

        // It comes before a login too.
        _api.Error = null;
        model.Logout();
        model = NewModel();
        await model.Start(false);
        await Assert.That(model.IsLogin).IsTrue();
        await Assert.That(model.Popup).IsEqualTo(Popup.Update);

        _api.Answer = Samples.Answer();
        await model.Refresh();
        await Assert.That(model.Popup).IsEqualTo(Popup.None);
    }

    [Test]
    public async Task SaysWhyAnUpdateFails()
    {
        _api.Answer = Samples.Answer(version: "1.1");
        var model = await LoggedIn();
        _updater.Error = new HttpRequestException();
        await model.InstallUpdate();
        await Assert.That(model.UpdateError).Contains("دانلود نشد");
        _updater.Error = null;
        _updater.IsRefused = true;
        await model.InstallUpdate();
        await Assert.That(model.UpdateError).Contains("اجازه");
        await Assert.That(_hasQuit || model.IsUpdating).IsFalse();

        // Postponed in the middle.
        _updater.Wait = new TaskCompletionSource();
        var updating = model.InstallUpdate();
        await Assert.That(model.IsUpdating).IsTrue();
        model.PostponeUpdate();
        await updating;
        await Assert.That(model.IsUpdating || model.HasUpdateError || _hasQuit).IsFalse();
        await Assert.That(model.Popup).IsEqualTo(Popup.None);

        // Not a setup: the browser takes it.
        _updater.Log.Clear();
        _api.Answer = Samples.Answer(version: "1.1", link: "https://dl.example/page");
        await model.Refresh();
        await model.InstallUpdate();
        await Assert.That(string.Join(",", _updater.Log)).IsEqualTo("browser https://dl.example/page");
    }

    [Test]
    public async Task SaysThatTheConnectionEnded()
    {
        var model = await LoggedIn();
        _connection.Dropped += model.OnDropped;
        await model.ConnectAsync();
        _connection.Drop();
        await Assert.That(model.IsOff && model.HasError).IsTrue();
    }

    private static async Task Eventually(Func<bool> done)
    {
        for (var i = 0; i < 100 && !done(); i++)
        {
            await Task.Delay(20);
        }
        await Assert.That(done()).IsTrue();
    }
}
