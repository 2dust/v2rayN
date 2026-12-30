using System.Text.Json.Nodes;

namespace GoodPing.Tests;

/// <summary>An API and a connection that only pretend, with servers that don't exist.</summary>
internal static class Samples
{
    public const string Id = "01234567-89ab-cdef-0123-456789abcdef";

    // 1 Dey 1405
    public static readonly DateTimeOffset Now = new(2026, 12, 22, 12, 0, 0, TimeSpan.Zero);

    private const long Giga = 1L << 30;

    private static readonly string[] _vipNames = ["🌐 VIP-A1", "🌐 VIP-A2", "⚡ VIP-A3", "🔒 VIP-Secure", "🇳🇱 VIP-Secure-Netherlands", "🦓 VIP-Zebra"];

    public static JsonObject Config(string type, JsonObject? stream = null, string address = "server.example", int port = 443, string name = "a name")
    {
        return new JsonObject
        {
            ["remarks"] = name,
            ["type"] = type,
            ["inbounds"] = new JsonArray(new JsonObject { ["port"] = 10808 }),
            ["outbounds"] = new JsonArray(
                new JsonObject
                {
                    ["tag"] = "proxy",
                    ["protocol"] = "vless",
                    ["settings"] = new JsonObject { ["address"] = address, ["port"] = port, ["id"] = Id, ["encryption"] = "none" },
                    ["streamSettings"] = stream?.DeepClone() ?? new JsonObject { ["network"] = "raw" },
                },
                new JsonObject { ["tag"] = "direct", ["protocol"] = "freedom", ["settings"] = new JsonObject { ["domainStrategy"] = "UseIP" } }),
            ["routing"] = new JsonObject
            {
                ["domainStrategy"] = "AsIs",
                ["rules"] = new JsonArray(
                    new JsonObject { ["type"] = "field", ["domain"] = new JsonArray("geosite:private"), ["outboundTag"] = "direct" },
                    new JsonObject { ["type"] = "field", ["ip"] = new JsonArray("geoip:ir"), ["outboundTag"] = "direct" },
                    new JsonObject { ["type"] = "field", ["network"] = "tcp,udp", ["outboundTag"] = "proxy" }),
            },
        };
    }

    public static ApiAnswer Answer(double usedGiga = 58, double totalGiga = 100, double days = 17.5, int vip = 6, int nim = 2,
        bool banned = false, string version = "1.0", bool required = false, string? link = "https://dl.example/setup.exe")
    {
        var configs = new JsonArray();
        for (var i = 0; i < vip; i++)
        {
            configs.Add(Config("vip", name: _vipNames[i % _vipNames.Length]));
        }
        for (var i = 0; i < nim; i++)
        {
            configs.Add(Config("nim", name: $"Nim{i + 1} نیم مصرف"));
        }
        var expire = days == 0 ? 0 : Now.AddDays(days).ToUnixTimeSeconds();
        return new ApiAnswer("ali4821", new JsonObject
        {
            ["update"] = new JsonObject
            {
                ["windows"] = new JsonObject
                {
                    ["version"] = version,
                    ["required"] = required,
                    ["links"] = new JsonObject { ["x64"] = link, ["x86"] = link },
                },
            },
            ["account"] = new JsonObject
            {
                ["email"] = "ali4821",
                ["blocked"] = banned,
                ["upload"] = 0,
                ["download"] = (long)(usedGiga * Giga),
                ["total"] = (long)(totalGiga * Giga),
                ["expire"] = expire,
            },
            ["servers"] = banned ? new JsonArray() : configs,
        }.ToJsonString());
    }

    public static Settings NewSettings()
    {
        return Settings.Load(Path.Combine(Path.GetTempPath(), "goodping-" + Guid.NewGuid().ToString("N")));
    }
}

internal sealed class FakeApi : IApi
{
    public ApiAnswer Answer { get; set; } = Samples.Answer();

    public ApiError? Error { get; set; }

    public int Calls { get; private set; }

    public Task<ApiAnswer> Get(string? user, int? proxyPort, CancellationToken cancel)
    {
        Calls++;
        return Error is { } error ? Task.FromException<ApiAnswer>(new ApiException(error)) : Task.FromResult(Answer);
    }
}

internal sealed class FakeUpdater : IUpdater
{
    public List<string> Log { get; } = [];

    public Exception? Error { get; set; }

    public bool IsRefused { get; set; }

    public TaskCompletionSource? Wait { get; set; }

    public bool CanInstall(Uri link)
    {
        return link.AbsolutePath.EndsWith(".exe");
    }

    public async Task<string> Download(Uri link, int? proxyPort, IProgress<double> progress, CancellationToken cancel)
    {
        Log.Add($"download {link}");
        if (Wait is { } wait)
        {
            progress.Report(45.6);
            await wait.Task.WaitAsync(cancel);
        }
        return Error is { } error ? throw error : "setup.exe";
    }

    public bool Install(string file)
    {
        Log.Add($"install {file}");
        return !IsRefused;
    }

    public void OpenBrowser(Uri link)
    {
        Log.Add($"browser {link}");
    }
}

internal sealed class FakeConnection : IConnection
{
    public event Action? Dropped;

    public List<string> Log { get; } = [];

    public ConnectError? Error { get; set; }

    /// <summary>When set, connecting takes until this ends.</summary>
    public TaskCompletionSource? Wait { get; set; }

    public int? Port { get; private set; }

    public async Task Start(Server server, bool tun, bool systemProxy, CancellationToken cancel)
    {
        Log.Add($"start {(server.Nim ? "nim" : "vip")}{(tun ? " tun" : "")}{(systemProxy ? " proxy" : "")}");
        if (Wait is { } wait)
        {
            await wait.Task.WaitAsync(cancel);
        }
        if (Error is { } error)
        {
            throw new ConnectException(error);
        }
        Port = 10909;
    }

    /// <summary>The pings by the name of the server. The others are silent.</summary>
    public Dictionary<string, int> Pings { get; } = [];

    public TaskCompletionSource? PingWait { get; set; }

    public async Task<int?> Ping(Server server, CancellationToken cancel)
    {
        if (PingWait is { } wait)
        {
            await wait.Task.WaitAsync(cancel);
        }
        return Pings.TryGetValue(server.Name, out var ping) ? ping : null;
    }

    public void SetSystemProxy(bool on)
    {
        Log.Add(on ? "proxy on" : "proxy off");
    }

    public void Stop()
    {
        Log.Add("stop");
        Port = null;
    }

    public void Drop()
    {
        Port = null;
        Dropped?.Invoke();
    }
}
