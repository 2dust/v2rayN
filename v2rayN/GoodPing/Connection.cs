using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;

namespace GoodPing;

public enum ConnectError
{
    /// <summary>The cores are missing or don't start.</summary>
    Core,

    /// <summary>Nothing comes back through the server.</summary>
    Server,

    /// <summary>The network adapter doesn't come up.</summary>
    Tun,
}

public sealed class ConnectException(ConnectError error, Exception? cause = null) : Exception(error.ToString(), cause)
{
    public ConnectError Error => error;
}

public interface IConnection
{
    /// <summary>A core ended by itself, and everything has been stopped and put back.</summary>
    event Action? Dropped;

    /// <summary>The local proxy, while connected.</summary>
    int? Port { get; }

    /// <summary>Connects, and returns once a page has come through the server.</summary>
    Task Start(Server server, bool tun, bool systemProxy, CancellationToken cancel);

    /// <summary>
    /// How long a small page takes through the server, in milliseconds. Null when none comes.
    /// It works beside the connection, and for many servers at once.
    /// </summary>
    Task<int?> Ping(Server server, CancellationToken cancel);

    void SetSystemProxy(bool on);

    /// <summary>Stops the cores and gives Windows its own settings back.</summary>
    void Stop();
}

public sealed class Connection(string folder, Settings settings) : IConnection
{
    private const int FavoritePort = 10909;

    private static readonly string[] _pages = ["http://www.gstatic.com/generate_204", "http://cp.cloudflare.com/generate_204"];

    // Over HTTPS the pages share one connection through the server, and only the first pays for opening it.
    private static readonly string[] _pingPages = ["https://www.gstatic.com/generate_204", "https://cp.cloudflare.com/generate_204"];

    private readonly Lock _lock = new();
    private readonly HashSet<int> _pingPorts = [];
    private Core? _xray;
    private Core? _singBox;
    private Task _cleanup = Task.CompletedTask;

    public event Action? Dropped;

    public int? Port { get; private set; }

    private string XrayPath => Path.Combine(folder, OperatingSystem.IsWindows() ? "xray.exe" : "xray");

    private string SingBoxPath => Path.Combine(folder, OperatingSystem.IsWindows() ? "sing-box.exe" : "sing-box");

    public async Task Start(Server server, bool tun, bool systemProxy, CancellationToken cancel)
    {
        Stop();
        try
        {
            var port = FreePort(FavoritePort) ?? FreePort(0) ?? throw new ConnectException(ConnectError.Core);
            var xray = _xray = Run(XrayPath, "run -c stdin:", CoreConfig.Xray(server, port));
            await Until(() => IsListening(port), xray, TimeSpan.FromSeconds(15), ConnectError.Core, cancel);
            // Windows' own settings are left alone until the server has answered.
            await Check(port, TimeSpan.FromSeconds(20), ConnectError.Server, cancel);

            if (tun)
            {
                await StartTun(server, port, cancel);
            }
            lock (_lock)
            {
                Port = port;
            }
            if (systemProxy)
            {
                SetSystemProxy(true);
            }
            var singBox = _singBox;
            xray.Exited += Drop;
            if (singBox is not null)
            {
                singBox.Exited += Drop;
            }
            if (!xray.IsRunning || singBox is { IsRunning: false })
            {
                throw new ConnectException(ConnectError.Core);
            }
        }
        catch
        {
            Stop();
            throw;
        }
    }

    public async Task<int?> Ping(Server server, CancellationToken cancel)
    {
        int port;
        lock (_pingPorts)
        {
            do
            {
                port = FreePort(0) ?? throw new ConnectException(ConnectError.Core);
            }
            while (!_pingPorts.Add(port));
        }
        try
        {
            using var xray = Run(XrayPath, "run -c stdin:", CoreConfig.Xray(server, port, onlyServer: true));
            await Until(() => IsListening(port), xray, TimeSpan.FromSeconds(15), ConnectError.Core, cancel);

            // The first page also opens the connection. The best of three is the ping.
            using var client = Http.Client(port, TimeSpan.FromSeconds(5));
            int? best = null;
            var failures = 0;
            for (var i = 0; i < 3 && failures < 2; i++)
            {
                var clock = Stopwatch.StartNew();
                try
                {
                    using var response = await client.GetAsync(_pingPages[failures], cancel);
                    if (response.StatusCode == HttpStatusCode.NoContent)
                    {
                        Trace.WriteLine($"ping {i}: {clock.ElapsedMilliseconds} ms");
                        best = Math.Min(best ?? int.MaxValue, Math.Max(1, (int)clock.ElapsedMilliseconds));
                        continue;
                    }
                }
                catch (Exception) when (!cancel.IsCancellationRequested)
                {
                    // The other page.
                }
                failures++;
            }
            return best;
        }
        catch (ConnectException)
        {
            return null;
        }
        finally
        {
            lock (_pingPorts)
            {
                _pingPorts.Remove(port);
            }
        }
    }

    public void SetSystemProxy(bool on)
    {
        lock (_lock)
        {
            if (on && Port is { } port)
            {
                // Saved first: should the app be killed, the next start clears the proxy.
                settings.ProxyIsSet = true;
                settings.Save();
                SystemProxy.Set(port);
            }
            else if (settings.ProxyIsSet)
            {
                SystemProxy.Clear();
                settings.ProxyIsSet = false;
                settings.Save();
            }
        }
    }

    public void Stop()
    {
        lock (_lock)
        {
            SetSystemProxy(false);
            StopTun();
            _xray?.Dispose();
            _xray = null;
            Port = null;
        }
    }

    /// <summary>Stops for good, as the app ends.</summary>
    public void Finish()
    {
        Stop();
        _cleanup.Wait(3000);
    }

    private void StopTun()
    {
        if (_singBox is not null)
        {
            _singBox.Dispose();
            _singBox = null;
            _cleanup = Task.Run(RemoveTun);
        }
    }

    /// <summary>The adapter outlives a sing-box that was killed. As in v2rayN's RemoveTunDevice.</summary>
    private static void RemoveTun()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }
        var id = new Guid(MD5.HashData(Encoding.UTF8.GetBytes("wintun" + CoreConfig.TunName)));
        var info = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "pnputil.exe"))
        {
            CreateNoWindow = true,
            UseShellExecute = false,
        };
        info.ArgumentList.Add("/remove-device");
        info.ArgumentList.Add($@"SWD\Wintun\{id:B}");
        try
        {
            using var process = Process.Start(info);
            process?.WaitForExit(5000);
        }
        catch (System.ComponentModel.Win32Exception e)
        {
            Trace.WriteLine(e);
        }
    }

    private void Drop()
    {
        lock (_lock)
        {
            if (Port is null)
            {
                return;
            }
            Stop();
        }
        Dropped?.Invoke();
    }

    private async Task StartTun(Server server, int port, CancellationToken cancel)
    {
        var domains = CoreConfig.Domains(server);
        // Where IPv6 is turned off in Windows, the adapter only comes up without it.
        foreach (var ipv6 in new[] { true, false })
        {
            StopTun();
            await _cleanup;
            await Task.Run(RemoveTun, cancel);
            _singBox = Run(SingBoxPath, "run -c stdin", CoreConfig.SingBox(port, XrayPath, domains, ipv6));
            try
            {
                await Until(() => Task.FromResult(HasTun()), _singBox, TimeSpan.FromSeconds(20), ConnectError.Tun, cancel);
                await Check(null, TimeSpan.FromSeconds(15), ConnectError.Tun, cancel);
                return;
            }
            catch (ConnectException) when (ipv6)
            {
                // Once more, without IPv6.
            }
        }
    }

    private static Core Run(string path, string arguments, string config)
    {
        try
        {
            return Core.Start(path, arguments, config);
        }
        catch (Exception e)
        {
            throw new ConnectException(ConnectError.Core, e);
        }
    }

    private static async Task Until(Func<Task<bool>> ready, Core core, TimeSpan time, ConnectError error, CancellationToken cancel)
    {
        var clock = Stopwatch.StartNew();
        while (!await ready())
        {
            if (!core.IsRunning || clock.Elapsed > time)
            {
                throw new ConnectException(error);
            }
            await Task.Delay(100, cancel);
        }
    }

    /// <summary>Asks for small pages until one comes, through the local proxy or as any other app would.</summary>
    private static async Task Check(int? proxyPort, TimeSpan time, ConnectError error, CancellationToken cancel)
    {
        var clock = Stopwatch.StartNew();
        for (var i = 0; clock.Elapsed < time; i++)
        {
            using var client = Http.Client(proxyPort, TimeSpan.FromSeconds(6));
            try
            {
                using var response = await client.GetAsync(_pages[i % _pages.Length], cancel);
                if (response.StatusCode == HttpStatusCode.NoContent)
                {
                    return;
                }
            }
            catch (Exception) when (!cancel.IsCancellationRequested)
            {
                // The next page, or the same again.
            }
            await Task.Delay(300, cancel);
        }
        throw new ConnectException(error);
    }

    private static bool HasTun()
    {
        return NetworkInterface.GetAllNetworkInterfaces()
            .Any(t => t.Name == CoreConfig.TunName && t.OperationalStatus is OperationalStatus.Up or OperationalStatus.Unknown);
    }

    private static async Task<bool> IsListening(int port)
    {
        // Windows tries a closed port for two seconds before it gives up.
        using var cancel = new CancellationTokenSource(200);
        try
        {
            using var client = new TcpClient();
            await client.ConnectAsync(IPAddress.Loopback, port, cancel.Token);
            return true;
        }
        catch (Exception e) when (e is SocketException or OperationCanceledException)
        {
            return false;
        }
    }

    /// <summary>The port itself, or any for 0. Null when another app has it.</summary>
    private static int? FreePort(int port)
    {
        try
        {
            using var listener = new TcpListener(IPAddress.Loopback, port) { ExclusiveAddressUse = true };
            listener.Start();
            return ((IPEndPoint)listener.LocalEndpoint).Port;
        }
        catch (SocketException)
        {
            return null;
        }
    }
}
