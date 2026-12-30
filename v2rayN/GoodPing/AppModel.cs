using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace GoodPing;

public enum Page
{
    Login,
    Home,
    Settings,
}

public enum State
{
    Off,
    Connecting,
    On,
}

public enum Popup
{
    None,
    Banned,
    Renew,
    Logout,
    Update,
}

/// <summary>Why an account can't connect.</summary>
internal enum Block
{
    None,
    Banned,
    Time,
    Traffic,
}

public abstract class Observable : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    protected bool Set<T>(ref T field, T value, [CallerMemberName] string name = "")
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
        {
            return false;
        }
        field = value;
        Changed(name);
        return true;
    }

    /// <summary>An empty name stands for every property.</summary>
    protected void Changed(string name)
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }
}

/// <summary>A server as the user sees it: its name and its ping, and nothing else about it.</summary>
public sealed class ServerItem(int index, Server server) : Observable
{
    private bool _isPicked;
    private bool _isTesting;
    private int? _ping;
    private bool _isSilent;

    public int Index => index;

    public bool Nim => server.Nim;

    public string Label => server.Name;

    internal Server Server => server;

    public bool IsPicked { get => _isPicked; set => Set(ref _isPicked, value); }

    public bool IsTesting { get => _isTesting; private set => Set(ref _isTesting, value); }

    /// <summary>The last test got no answer.</summary>
    public bool IsSilent { get => _isSilent; private set => Set(ref _isSilent, value); }

    public bool HasPing => _ping is not null;

    public string Ping => _ping is { } ping ? $"{ping} ms" : "";

    internal void StartTest()
    {
        ShowPing(null, false);
        IsTesting = true;
    }

    internal void EndTest(int? ping)
    {
        IsTesting = false;
        ShowPing(ping, ping is null);
    }

    internal void ForgetTest()
    {
        IsTesting = false;
        ShowPing(null, false);
    }

    private void ShowPing(int? ping, bool isSilent)
    {
        _ping = ping;
        Changed(nameof(HasPing));
        Changed(nameof(Ping));
        IsSilent = isSilent;
    }
}

/// <summary>Everything the window shows and does. All of it runs on the thread of the window.</summary>
public sealed class AppModel : Observable
{
    private const int TestsAtOnce = 10;

    private static readonly TimeSpan _refreshEvery = TimeSpan.FromMinutes(5);

    private readonly Settings _settings;
    private readonly IApi _api;
    private readonly IConnection _connection;
    private readonly IUpdater _updater;
    private readonly Func<DateTimeOffset> _now;

    private Account? _account;
    private DateTimeOffset _refreshedAt;
    private bool _isRefreshing;
    private Block _lastBlock;

    private Update? _update;
    private string? _postponed;
    private CancellationTokenSource? _updateCancel;
    private double _updateShare;
    private string _updateError = "";

    private CancellationTokenSource? _connectCancel;
    private Task _connecting = Task.CompletedTask;
    private ServerItem? _target;
    private List<ServerItem> _items = [];
    private CancellationTokenSource? _testCancel;

    private Page _page;
    private State _state;
    private Popup _popup;
    private string _loginText = "";
    private string _loginError = "";
    private string _error = "";
    private bool _isLoggingIn;

    public AppModel(Settings settings, IApi api, IConnection connection, IUpdater updater, Func<DateTimeOffset>? now = null)
    {
        _settings = settings;
        _api = api;
        _connection = connection;
        _updater = updater;
        _now = now ?? (() => DateTimeOffset.UtcNow);
    }

    /// <summary>Tun mode needs the rights of an administrator, and the app has them.</summary>
    public Func<bool> IsAdmin { get; init; } = () => Environment.IsPrivilegedProcess;

    /// <summary>Starts the app again as an administrator, to connect at once. False when the user says no.</summary>
    public Func<bool> RestartAsAdmin { get; init; } = () => false;

    /// <summary>Ends the app, so that an update can take its place.</summary>
    public Action Quit { get; init; } = () => { };

    /// <summary>What the API is asked for something newer than.</summary>
    public string Version { get; init; } = Update.Current;

    /// <summary>The window has something to say, and may be hidden.</summary>
    public event Action? NeedsAttention;

    #region What the window shows

    public ObservableCollection<ServerItem> Servers { get; } = [];

    public Page Page
    {
        get => _page;
        private set
        {
            if (Set(ref _page, value))
            {
                Changed("");
            }
        }
    }

    public State State
    {
        get => _state;
        private set
        {
            if (Set(ref _state, value))
            {
                Changed("");
            }
        }
    }

    /// <summary>One at a time: a required update before all, and an optional one after the others.</summary>
    public Popup Popup
    {
        get => MustUpdate ? Popup.Update
            : _popup != Popup.None ? _popup
            : HasUpdate && _postponed != _update!.Version ? Popup.Update
            : Popup.None;
        private set
        {
            _popup = value;
            Changed("");
        }
    }

    public bool IsLogin => Page == Page.Login;
    public bool IsHome => Page == Page.Home;
    public bool IsSettings => Page == Page.Settings;

    public bool IsOff => State == State.Off;
    public bool IsConnecting => State == State.Connecting;
    public bool IsOn => State == State.On;

    public bool IsPopupOpen => Popup != Popup.None;
    public bool IsSupportPopup => Popup is Popup.Banned or Popup.Renew;
    public bool IsLogoutPopup => Popup == Popup.Logout;
    public bool IsUpdatePopup => Popup == Popup.Update;

    public string SupportId => "@" + Support.Id;

    public string SupportTitle => Popup == Popup.Banned ? "حساب شما مسدود شده است"
        : FindBlock() == Block.Time ? "زمان اشتراک شما تمام شده"
        : "حجم اشتراک شما تمام شده";

    public string SupportText => Popup == Popup.Banned
        ? "برای پیگیری، در تلگرام به پشتیبانی پیام بدهید:"
        : "برای تمدید، در تلگرام به پشتیبانی پیام بدهید:";

    public string VersionText => $"نسخه‌ی v{Version}";

    public bool HasUpdate => _update is not null;
    public bool MustUpdate => _update is { Required: true };
    public bool MayPostpone => !MustUpdate;
    public string UpdateTitle => MustUpdate ? "باید برنامه را آپدیت کنید" : "نسخه‌ی جدید آماده است";

    public string UpdateText => MustUpdate
        ? $"نسخه‌ی شما v{Version} است. برای ادامه‌ی استفاده، v{_update?.Version} را نصب کنید."
        : $"نسخه‌ی شما v{Version} است و v{_update?.Version} آمده است.";

    public string UpdateOffer => $"آپدیت به v{_update?.Version}";

    public bool IsUpdating => _updateCancel is not null;
    public string UpdateAction => IsUpdating ? Texts.Digits($"در حال دانلود… {Math.Floor(UpdateShare):0}٪") : "آپدیت";
    public string UpdateError => _updateError;
    public bool HasUpdateError => _updateError.Length > 0;

    /// <summary>How much of the update is here, from 0 to 100.</summary>
    public double UpdateShare
    {
        get => _updateShare;
        private set
        {
            if (Set(ref _updateShare, value))
            {
                Changed(nameof(UpdateAction));
            }
        }
    }

    public string LoginText
    {
        get => _loginText;
        set
        {
            if (Set(ref _loginText, value))
            {
                LoginError = "";
            }
        }
    }

    public string LoginError { get => _loginError; private set => Set(ref _loginError, value); }

    public bool IsLoggingIn
    {
        get => _isLoggingIn;
        private set
        {
            if (Set(ref _isLoggingIn, value))
            {
                Changed(nameof(LoginAction));
            }
        }
    }

    public string LoginAction => IsLoggingIn ? "در حال ورود…" : "ورود";

    public bool IsNim => _settings.Nim;
    public bool IsVip => !_settings.Nim;
    public bool HasNoServers => Servers.Count == 0;
    public bool HasServers => Servers.Count > 0;
    public string ServerCount => Texts.Digits($"{Servers.Count} سرور");

    public bool IsTesting => _testCancel is not null;
    public string TestAction => IsTesting ? "در حال تست…" : "تست پینگ همه";

    public string Status => State switch
    {
        State.On => "متصل",
        State.Connecting => "در حال اتصال…",
        _ => "متصل نیست",
    };

    public string Hint => State switch
    {
        State.On => $"{_target?.Label}، برای قطع بزنید",
        State.Connecting => $"{_target?.Label}، برای لغو بزنید",
        _ => _error.Length > 0 ? _error : "برای اتصال بزنید",
    };

    public bool HasError => IsOff && _error.Length > 0;

    public string DialAction => State switch
    {
        State.On => "قطع اتصال",
        State.Connecting => "لغو اتصال",
        _ => "اتصال",
    };

    public bool Tun
    {
        get => _settings.Tun;
        set
        {
            if (_settings.Tun != value)
            {
                _settings.Tun = value;
                _settings.Save();
                Changed(nameof(Tun));
                if (State != State.Off)
                {
                    Connect();
                }
            }
        }
    }

    public bool SystemProxy
    {
        get => _settings.SystemProxy;
        set
        {
            if (_settings.SystemProxy != value)
            {
                _settings.SystemProxy = value;
                _settings.Save();
                Changed(nameof(SystemProxy));
                if (State == State.On && (Tun || value))
                {
                    _connection.SetSystemProxy(value);
                }
                else if (State != State.Off)
                {
                    Connect();
                }
            }
        }
    }

    public string User => _account?.User ?? "";

    public bool HasExpiry => _account?.Expire > 0;
    public string Days => HasExpiry ? Texts.Digits($"{_account!.DaysLeft(_now())}") : "نامحدود";
    public string DaysUnit => HasExpiry ? "روز" : "";
    public string ExpiryDate => HasExpiry ? $"تا {Texts.Date(_account!.Expire)}" : "بدون تاریخ پایان";

    public bool HasLimit => _account?.Total > 0;
    public string Traffic => HasLimit ? Texts.Size(_account!.Left).Number : "نامحدود";

    public string TrafficUnit
    {
        get
        {
            if (!HasLimit)
            {
                return "";
            }
            var (number, unit) = Texts.Size(_account!.Total);
            return $"{Texts.Size(_account.Left).Unit} از {number} {unit}";
        }
    }

    /// <summary>What is left of the traffic, from 0 to 100.</summary>
    public double TrafficShare => HasLimit ? 100.0 * _account!.Left / _account.Total : 100;

    #endregion What the window shows

    /// <summary>Opens the last account, and asks the API what has changed since.</summary>
    public async Task Start(bool connect)
    {
        if (_settings.ProxyIsSet)
        {
            // Left behind by a run that was killed. Without this there is no internet.
            _connection.Stop();
        }
        if (_settings.LoadAccount() is { } answer)
        {
            Open(answer);
            Page = Page.Home;
            if (connect)
            {
                Connect();
            }
        }
        await Refresh();
    }

    public async Task Login()
    {
        if (IsLoggingIn)
        {
            return;
        }
        if (Api.FindUser(LoginText) is not { } user)
        {
            LoginError = "ایمیل را وارد کنید";
            return;
        }
        LoginError = "";
        IsLoggingIn = true;
        try
        {
            var answer = await _api.Get(user, null, CancellationToken.None);
            _settings.SaveAccount(answer);
            _refreshedAt = _now();
            _lastBlock = Block.None;
            Open(answer);
            Page = Page.Home;
            LoginText = "";
            CheckBlocked();
        }
        catch (ApiException e)
        {
            LoginError = e.Error switch
            {
                ApiError.UnknownUser => "این ایمیل پیدا نشد",
                ApiError.NoAddress => "آدرس API در برنامه تنظیم نشده است",
                _ => "به سرور وصل نشد. اینترنت را بررسی کنید و دوباره بزنید",
            };
        }
        finally
        {
            IsLoggingIn = false;
        }
    }

    public void AskLogout()
    {
        Popup = Popup.Logout;
    }

    public void Logout()
    {
        Popup = Popup.None;
        Disconnect();
        _testCancel?.Cancel();
        _settings.SaveAccount(null);
        _settings.VipIndex = 0;
        _settings.NimIndex = 0;
        _settings.Nim = false;
        _settings.Save();
        _account = null;
        _error = "";
        _items = [];
        Servers.Clear();
        Page = Page.Login;
    }

    public void ClosePopup()
    {
        Popup = Popup.None;
    }

    /// <summary>Not now. The settings still offer it, and so does the next start.</summary>
    public void PostponeUpdate()
    {
        _updateCancel?.Cancel();
        _updateError = "";
        _postponed = _update?.Version;
        Changed("");
    }

    /// <summary>The user comes back to it.</summary>
    public void OfferUpdate()
    {
        _postponed = null;
        Changed("");
    }

    public async Task InstallUpdate()
    {
        if (_update is not { } update || IsUpdating)
        {
            return;
        }
        if (!_updater.CanInstall(update.Link))
        {
            _updater.OpenBrowser(update.Link);
            return;
        }
        var cancel = _updateCancel = new CancellationTokenSource();
        _updateError = "";
        UpdateShare = 0;
        Changed("");
        try
        {
            // Comes on the thread of the window, as this does.
            var progress = new Progress<double>(t =>
            {
                if (_updateCancel == cancel)
                {
                    UpdateShare = t;
                }
            });
            var file = await _updater.Download(update.Link, _connection.Port, progress, cancel.Token);
            cancel.Token.ThrowIfCancellationRequested();
            if (_updater.Install(file))
            {
                Quit();
            }
            else
            {
                _updateError = "نصب شروع نشد. دوباره بزنید و اجازه‌ی ویندوز را بدهید";
            }
        }
        catch (Exception) when (cancel.IsCancellationRequested)
        {
            // Postponed.
        }
        catch (Exception e)
        {
            Trace.WriteLine(e);
            _updateError = "دانلود نشد. دوباره بزنید یا با مرورگر دانلود کنید";
        }
        finally
        {
            _updateCancel = null;
            Changed("");
        }
    }

    public void OpenUpdateInBrowser()
    {
        if (_update is { } update)
        {
            _updater.OpenBrowser(update.Link);
        }
    }

    public void OpenSettings()
    {
        Page = Page.Settings;
        _ = Refresh();
    }

    public void OpenHome()
    {
        Page = Page.Home;
    }

    public void PickTab(bool nim)
    {
        if (_settings.Nim != nim)
        {
            _settings.Nim = nim;
            _settings.Save();
            ShowServers();
        }
    }

    public void PickServer(ServerItem item)
    {
        if (IsNim)
        {
            _settings.NimIndex = item.Index;
        }
        else
        {
            _settings.VipIndex = item.Index;
        }
        _settings.Save();
        foreach (var server in Servers)
        {
            server.IsPicked = server == item;
        }
        if (State != State.Off && _target != item)
        {
            Connect();
        }
    }

    /// <summary>The big button.</summary>
    public void Toggle()
    {
        if (State == State.Off)
        {
            Connect();
        }
        else
        {
            Disconnect();
        }
    }

    public void Connect()
    {
        _ = ConnectAsync();
    }

    public void Disconnect()
    {
        _connectCancel?.Cancel();
        _connection.Stop();
        State = State.Off;
    }

    /// <summary>Called every few seconds.</summary>
    public async Task Tick()
    {
        CheckBlocked();
        if (_now() - _refreshedAt >= _refreshEvery)
        {
            await Refresh();
        }
    }

    public void OnDropped()
    {
        if (State == State.On)
        {
            State = State.Off;
            Fail("اتصال قطع شد. دوباره وصل شوید");
            NeedsAttention?.Invoke();
        }
    }

    internal async Task ConnectAsync()
    {
        _connectCancel?.Cancel();
        var cancel = _connectCancel = new CancellationTokenSource();
        if (State == State.On)
        {
            _connection.Stop();
        }
        State = State.Off;
        _error = "";
        Changed("");

        if (MustUpdate)
        {
            NeedsAttention?.Invoke();
            return;
        }
        if (!Tun && !SystemProxy)
        {
            Fail("اول Tun mode یا System proxy را روشن کنید");
            return;
        }
        if (FindBlock() != Block.None)
        {
            // The subscription may have been renewed a moment ago.
            await Refresh();
            if (cancel.IsCancellationRequested || _account is null || MustUpdate)
            {
                return;
            }
            if (FindBlock() != Block.None)
            {
                ShowBlock();
                return;
            }
        }
        if (Servers.FirstOrDefault(t => t.IsPicked) is not { } item)
        {
            Fail("سروری در این بخش نیست");
            return;
        }
        if (Tun && !IsAdmin())
        {
            if (!RestartAsAdmin())
            {
                Fail("Tun mode به اجازه‌ی مدیر ویندوز نیاز دارد");
            }
            return;
        }

        _target = item;
        State = State.Connecting;
        var previous = _connecting;
        var mine = _connecting = Run();
        await mine;

        async Task Run()
        {
            try
            {
                await previous;
                cancel.Token.ThrowIfCancellationRequested();
                await Task.Run(() => _connection.Start(item.Server, Tun, SystemProxy, cancel.Token), cancel.Token);
                if (cancel.IsCancellationRequested)
                {
                    _connection.Stop();
                    return;
                }
                State = State.On;
                _ = Refresh();
            }
            catch (Exception) when (cancel.IsCancellationRequested)
            {
                // Something newer has taken over.
            }
            catch (Exception e)
            {
                State = State.Off;
                Fail((e as ConnectException)?.Error switch
                {
                    ConnectError.Server => "این سرور جواب نمی‌دهد. سرور دیگری را امتحان کنید",
                    ConnectError.Tun => "Tun mode روشن نشد. با System proxy امتحان کنید",
                    _ => "برنامه کامل نصب نشده یا آنتی‌ویروس جلوی آن را گرفته",
                });
            }
        }
    }

    /// <summary>Asks for a page through every server of both tabs at once, and writes the time next to it.</summary>
    public async Task TestAll()
    {
        if (IsTesting || _items.Count == 0)
        {
            return;
        }
        if (FindBlock() != Block.None)
        {
            ShowBlock();
            return;
        }
        var cancel = _testCancel = new CancellationTokenSource();
        Changed("");
        using var room = new SemaphoreSlim(TestsAtOnce);
        try
        {
            await Task.WhenAll(_items.ToArray().Select(Test));
        }
        finally
        {
            _testCancel = null;
            Changed("");
        }

        async Task Test(ServerItem item)
        {
            item.StartTest();
            try
            {
                await room.WaitAsync(cancel.Token);
                try
                {
                    item.EndTest(await Task.Run(() => _connection.Ping(item.Server, cancel.Token), cancel.Token));
                }
                finally
                {
                    room.Release();
                }
            }
            catch (Exception) when (cancel.IsCancellationRequested)
            {
                item.ForgetTest();
            }
            catch (Exception e)
            {
                Trace.WriteLine(e);
                item.EndTest(null);
            }
        }
    }

    internal async Task Refresh()
    {
        if (_isRefreshing)
        {
            return;
        }
        _isRefreshing = true;
        var user = _account?.User;
        try
        {
            var answer = await _api.Get(user, _connection.Port, CancellationToken.None);
            if (_account?.User != user)
            {
                return;
            }
            if (user is null)
            {
                Announce(answer);
                return;
            }
            _settings.SaveAccount(answer);
            Open(answer);
            CheckBlocked();
        }
        catch (ApiException e)
        {
            // The servers may still work: the last answer stays.
            Trace.WriteLine(e);
        }
        finally
        {
            _refreshedAt = _now();
            _isRefreshing = false;
        }
    }

    /// <summary>Takes over what the API says about the versions of the app.</summary>
    private void Announce(ApiAnswer answer)
    {
        var update = Update.Find(answer.Body, Version, Update.Architecture);
        if (update == _update)
        {
            return;
        }
        var must = MustUpdate;
        _update = update;
        _updateCancel?.Cancel();
        _updateError = "";
        if (MustUpdate && !must)
        {
            Disconnect();
            _testCancel?.Cancel();
            NeedsAttention?.Invoke();
        }
        Changed("");
    }

    private void Open(ApiAnswer answer)
    {
        Announce(answer);
        var account = answer.ToAccount();
        _account = account;
        // The items stay as long as their servers do, and keep their pings.
        var before = _items;
        var counts = new Dictionary<bool, int>();
        _items = account.Servers.Select(server =>
        {
            var index = counts.GetValueOrDefault(server.Nim);
            counts[server.Nim] = index + 1;
            return before.FirstOrDefault(t => t.Index == index && t.Nim == server.Nim && t.Label == server.Name
                && JsonNode.DeepEquals(t.Server.Config, server.Config)) ?? new ServerItem(index, server);
        }).ToList();
        ShowServers();
    }

    private void ShowServers()
    {
        var mine = _items.Where(t => t.Nim == IsNim).ToArray();
        var count = mine.Length;
        var picked = Math.Clamp(IsNim ? _settings.NimIndex : _settings.VipIndex, 0, Math.Max(0, count - 1));
        if (IsNim)
        {
            _settings.NimIndex = picked;
        }
        else
        {
            _settings.VipIndex = picked;
        }
        if (!Servers.SequenceEqual(mine))
        {
            Servers.Clear();
            foreach (var item in mine)
            {
                Servers.Add(item);
            }
        }
        foreach (var server in Servers)
        {
            server.IsPicked = server.Index == picked;
        }
        Changed("");
    }

    private Block FindBlock()
    {
        return _account switch
        {
            null => Block.None,
            { IsBanned: true } => Block.Banned,
            { } account when account.IsExpired(_now()) => Block.Time,
            { IsUsedUp: true } => Block.Traffic,
            _ => Block.None,
        };
    }

    private void ShowBlock()
    {
        Popup = FindBlock() == Block.Banned ? Popup.Banned : Popup.Renew;
    }

    /// <summary>Once the account is banned, or its time or traffic runs out: disconnects, and says where to ask.</summary>
    private void CheckBlocked()
    {
        var block = FindBlock();
        if (block != Block.None && block != _lastBlock)
        {
            Disconnect();
            ShowBlock();
            NeedsAttention?.Invoke();
        }
        else if (block == Block.None && _popup is Popup.Banned or Popup.Renew)
        {
            Popup = Popup.None;
        }
        _lastBlock = block;
    }

    private void Fail(string error)
    {
        _error = error;
        Changed("");
    }
}
