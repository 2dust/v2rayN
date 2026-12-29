using System.Net;
using System.Net.Http;
using System.Net.NetworkInformation;
using System.Text.Json.Nodes;
using Microsoft.Win32;

namespace GoodPing.Tests;

/// <summary>
/// Connects for real: an Xray on this computer plays the server. For Windows, as an administrator,
/// with GOODPING_BIN set to the folder of the cores. It changes the proxy and the routes for a moment.
/// </summary>
[NotInParallel]
public class ServerTests
{
    private static readonly string? _bin = Environment.GetEnvironmentVariable("GOODPING_BIN");

    [Test]
    [Arguments("raw", false)]
    [Arguments("whisper", false)]
    [Arguments("raw", true)]
    [Arguments("whisper", true)]
    public async Task Connects(string kind, bool tun)
    {
        if (string.IsNullOrEmpty(_bin) || !OperatingSystem.IsWindows())
        {
            Skip.Test("GOODPING_BIN is not set");
            return;
        }

        const int Port = 25353;
        var log = Path.GetTempFileName();
        var stream = new JsonObject { ["network"] = "raw" };
        if (kind != "raw")
        {
            stream["finalmask"] = new JsonObject
            {
                ["tcp"] = new JsonArray(new JsonObject { ["type"] = kind, ["settings"] = new JsonObject() }),
            };
        }
        var serverConfig = new JsonObject
        {
            ["log"] = new JsonObject { ["access"] = log, ["loglevel"] = "warning" },
            ["inbounds"] = new JsonArray(new JsonObject
            {
                ["listen"] = "127.0.0.1",
                ["port"] = Port,
                ["protocol"] = "vless",
                ["settings"] = new JsonObject { ["clients"] = new JsonArray(new JsonObject { ["id"] = Samples.Id }), ["decryption"] = "none" },
                ["streamSettings"] = stream.DeepClone(),
            }),
            ["outbounds"] = new JsonArray(new JsonObject { ["protocol"] = "freedom" }),
        };
        // The same file as the client's, so the tunnel leaves the server alone too.
        using var server = Core.Start(Path.Combine(_bin, "xray.exe"), "run -c stdin:", serverConfig.ToJsonString());

        var settings = Samples.NewSettings();
        var connection = new Connection(_bin, settings);
        var clock = System.Diagnostics.Stopwatch.StartNew();
        await connection.Start(new Server(false, "a", Samples.Config("vip", stream, "127.0.0.1", Port)), tun, !tun, CancellationToken.None);
        Console.WriteLine($"{kind}, tun {tun}: connected after {clock.Elapsed.TotalSeconds:0.0} s");

        // All at once, beside the connection: ten that answer, and one that doesn't.
        clock.Restart();
        var pings = await Task.WhenAll(Enumerable.Range(0, 11).Select(i => connection.Ping(
            new Server(false, "a", Samples.Config("vip", stream, "127.0.0.1", i == 10 ? 9 : Port)), CancellationToken.None)));
        Console.WriteLine($"pings after {clock.Elapsed.TotalSeconds:0.0} s: {string.Join(" ", pings.Select(t => t?.ToString() ?? "none"))}");
        await Assert.That(pings.Take(10).All(t => t is > 0 and < 5000)).IsTrue();
        await Assert.That(pings[10]).IsNull();

        await Assert.That(HasTun()).IsEqualTo(tun);
        await Assert.That(SystemProxyNow()).IsEqualTo(tun ? "" : $"127.0.0.1:{connection.Port}");
        var before = Accepted(log);
        using (var client = Http.Client(tun ? null : connection.Port, TimeSpan.FromSeconds(20)))
        {
            var page = await client.GetAsync("https://www.cloudflare.com/cdn-cgi/trace");
            await Assert.That(page.StatusCode).IsEqualTo(HttpStatusCode.OK);
        }
        await Assert.That(Accepted(log)).IsGreaterThan(before);

        connection.Stop();
        await Assert.That(SystemProxyNow()).IsEqualTo("");
        for (var i = 0; i < 50 && HasTun(); i++)
        {
            await Task.Delay(100);
        }
        await Assert.That(HasTun()).IsFalse();
        before = Accepted(log);
        using (var client = Http.Client(null, TimeSpan.FromSeconds(20)))
        {
            await client.GetAsync("https://www.cloudflare.com/cdn-cgi/trace");
        }
        await Assert.That(Accepted(log)).IsEqualTo(before);
    }

    [Test]
    public async Task GivesUpOnASilentServer()
    {
        if (string.IsNullOrEmpty(_bin) || !OperatingSystem.IsWindows())
        {
            Skip.Test("GOODPING_BIN is not set");
            return;
        }
        var connection = new Connection(_bin, Samples.NewSettings());
        var error = await Assert.ThrowsAsync<ConnectException>(() =>
            connection.Start(new Server(false, "a", Samples.Config("vip", null, "127.0.0.1", 9)), true, true, CancellationToken.None));
        await Assert.That(error!.Error).IsEqualTo(ConnectError.Server);
        await Assert.That(SystemProxyNow()).IsEqualTo("");
        await Assert.That(System.Diagnostics.Process.GetProcessesByName("xray").Length).IsEqualTo(0);
    }

    private static bool HasTun()
    {
        return NetworkInterface.GetAllNetworkInterfaces().Any(t => t.Name == CoreConfig.TunName);
    }

    private static int Accepted(string log)
    {
        using var file = new StreamReader(new FileStream(log, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete));
        return file.ReadToEnd().Split('\n').Count(t => t.Contains(" accepted "));
    }

    private static string SystemProxyNow()
    {
        if (!OperatingSystem.IsWindows())
        {
            return "";
        }
        using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Internet Settings");
        return key?.GetValue("ProxyEnable") is 1 ? (string)key.GetValue("ProxyServer")! : "";
    }
}
