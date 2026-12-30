using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using System.Text.Json.Nodes;

namespace GoodPing.Tests;

public class LogicTests
{
    [Test]
    public async Task ReadsAnAccount()
    {
        var account = Samples.Answer().ToAccount();
        await Assert.That(account.Servers.Count(t => !t.Nim)).IsEqualTo(6);
        await Assert.That(account.Servers.Count(t => t.Nim)).IsEqualTo(2);
        await Assert.That(account.Servers[0].Name).IsEqualTo("🌐 VIP-A1");
        await Assert.That(account.DaysLeft(Samples.Now)).IsEqualTo(18);
        await Assert.That(account.Left).IsEqualTo(42L << 30);
        await Assert.That(account.IsExpired(Samples.Now) || account.IsUsedUp).IsFalse();
    }

    [Test]
    public async Task ZeroStandsForNoLimit()
    {
        var account = Samples.Answer(usedGiga: 500, totalGiga: 0, days: 0).ToAccount();
        await Assert.That(account.IsExpired(Samples.Now) || account.IsUsedUp).IsFalse();
    }

    [Test]
    public async Task KnowsTheEnd()
    {
        await Assert.That(Samples.Answer(usedGiga: 100).ToAccount().IsUsedUp).IsTrue();
        await Assert.That(Samples.Answer(days: -0.1).ToAccount().IsExpired(Samples.Now)).IsTrue();
        await Assert.That(Samples.Answer(days: -0.1).ToAccount().DaysLeft(Samples.Now)).IsEqualTo(0);
    }

    [Test]
    [Arguments("ali4821", "ali4821")]
    [Arguments("  ali4821@goodping.com ", "ali4821")]
    [Arguments("https://api.example.com/sub?b64=1&email=ali4821", "ali4821")]
    [Arguments("", null)]
    [Arguments("two words", null)]
    [Arguments("https://api.example.com/sub", null)]
    public async Task FindsTheUser(string text, string? user)
    {
        await Assert.That(Api.FindUser(text)).IsEqualTo(user);
    }

    [Test]
    [Arguments("https://api.example.com", "https://api.example.com/app?email=a%26b")]
    [Arguments("api.example.com/\n", "https://api.example.com/app?email=a%26b")]
    [Arguments("http://1.2.3.4:8080", "http://1.2.3.4:8080/app?email=a%26b")]
    [Arguments("http://1.2.3.4:8080/sub?email=USERNAME", "http://1.2.3.4:8080/app?email=a%26b")]
    [Arguments("https://example.com/api/app/", "https://example.com/api/app?email=a%26b")]
    [Arguments("", null)]
    [Arguments("<!DOCTYPE html>\n<html>", null)]
    public async Task FindsTheLink(string address, string? link)
    {
        await Assert.That(Api.Link(address, "a&b")?.AbsoluteUri).IsEqualTo(link);
    }

    [Test]
    public async Task KnowsItsAddressesAndItsVersion()
    {
        await Assert.That(Api.BuiltIn("Api")).IsEqualTo("https://napi.sibdoni.com");
        await Assert.That(Api.BuiltIn("ApiBackup")).IsEqualTo("https://raw.githubusercontent.com/digikeln/digikeln/refs/heads/main/digikeln2");
        await Assert.That(Update.Current).IsEqualTo("1.0");
    }

    private static (int, string) Answer(string page)
    {
        return page switch
        {
            "/app" => (200, """{"update": {"windows": {"version": "1.0"}}}"""),
            "/app?email=ali4821" => (200, Samples.Answer().Body),
            "/app?email=nobody" => (404, "<p>user not found</p>"),
            "/app?email=broken" => (500, "<p>user not found</p>"),
            "/app?email=strange" => (200, "<html>not the API</html>"),
            _ => (404, "<p>some other page</p>"),
        };
    }

    [Test]
    public async Task AsksTheApi()
    {
        using var web = new Web(Answer);
        var api = new Api(web.Address, "");

        await Assert.That(await api.Get("ali4821", null, CancellationToken.None)).IsEqualTo(Samples.Answer());
        await Assert.That((await api.Get(null, null, CancellationToken.None)).User).IsNull();

        async Task<ApiError> Error(Api api, string user)
        {
            return (await Assert.ThrowsAsync<ApiException>(() => api.Get(user, null, CancellationToken.None)))!.Error;
        }
        await Assert.That(await Error(api, "nobody")).IsEqualTo(ApiError.UnknownUser);
        await Assert.That(await Error(api, "broken")).IsEqualTo(ApiError.Unreachable);
        await Assert.That(await Error(api, "strange")).IsEqualTo(ApiError.Unreachable);
        await Assert.That(await Error(api, "other")).IsEqualTo(ApiError.Unreachable);
        await Assert.That(await Error(new Api("http://127.0.0.1:1", ""), "a")).IsEqualTo(ApiError.Unreachable);
        await Assert.That(await Error(new Api("", ""), "a")).IsEqualTo(ApiError.NoAddress);
    }

    [Test]
    public async Task ReadsTheOtherAddressAfterFourSeconds()
    {
        using var over = new ManualResetEventSlim();
        using var silent = new Web(_ =>
        {
            over.Wait();
            return (200, "");
        });
        using var web = new Web(Answer);
        using var page = new Web(_ => (200, web.Address + "\n"));
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var answer = await new Api(silent.Address, page.Address + "/other").Get("ali4821", null, CancellationToken.None);
        var time = clock.Elapsed.TotalSeconds;
        over.Set();
        await Assert.That(answer).IsEqualTo(Samples.Answer());
        await Assert.That(time).IsBetween(3.9, 6);

        // A server that is down says so at once, or gives an answer of its own.
        await Assert.That(await new Api(page.Address, page.Address).Get("ali4821", null, CancellationToken.None)).IsEqualTo(answer);
        // An unknown user is an answer.
        var asked = false;
        using var other = new Web(_ =>
        {
            asked = true;
            return (200, "");
        });
        var error = await Assert.ThrowsAsync<ApiException>(() => new Api(web.Address, other.Address).Get("nobody", null, CancellationToken.None));
        await Assert.That(error!.Error).IsEqualTo(ApiError.UnknownUser);
        await Assert.That(asked).IsFalse();
        // The page holds something else.
        using var wrong = new Web(_ => (200, "<html>filtered</html>"));
        error = await Assert.ThrowsAsync<ApiException>(() => new Api("http://127.0.0.1:1", wrong.Address).Get("a", null, CancellationToken.None));
        await Assert.That(error!.Error).IsEqualTo(ApiError.Unreachable);
    }

    [Test]
    [Arguments("1.1", "1.0", 1)]
    [Arguments("v1.10", "1.9", 1)]
    [Arguments("1.0", "1", 0)]
    [Arguments("1.0.1", "1.0", 1)]
    [Arguments("0.9", "1.0", -1)]
    public async Task ComparesVersions(string one, string other, int order)
    {
        await Assert.That(Math.Sign(Update.Compare(one, other))).IsEqualTo(order);
    }

    [Test]
    public async Task FindsTheUpdateForThisWindows()
    {
        const string Body = """
            {"update": {"windows": {"version": "1.2", "required": true, "links": {"x64": "https://dl.example/64.exe", "x86": null}}}}
            """;
        await Assert.That(Update.Find(Body, "1.0", "x64")).IsEqualTo(new Update("1.2", true, new Uri("https://dl.example/64.exe")));
        // No link, no update: nobody is locked out of the app.
        await Assert.That(Update.Find(Body, "1.0", "x86")).IsNull();
        await Assert.That(Update.Find(Body, "1.2", "x64")).IsNull();
        await Assert.That(Update.Find(Body.Replace("1.2", "soon"), "1.0", "x64")).IsNull();
        await Assert.That(Update.Find("{}", "1.0", "x64")).IsNull();
    }

    [Test]
    public async Task DownloadsTheSetup()
    {
        using var web = new Web(page => page switch
        {
            "/setup.exe" => (200, "MZ" + new string('x', 200_000)),
            "/page.exe" => (200, "<html>sign in</html>"),
            _ => (404, "MZ"),
        });
        var folder = Path.Combine(Path.GetTempPath(), "goodping-" + Guid.NewGuid().ToString("N"));
        var updater = new Updater(folder);
        var shares = new Shares();
        var file = await updater.Download(new Uri(web.Address + "/setup.exe"), null, shares, CancellationToken.None);
        await Assert.That(new FileInfo(file).Length).IsEqualTo(200_002);
        await Assert.That(shares.Last).IsEqualTo(100);
        await Assert.ThrowsAsync<InvalidDataException>(() => updater.Download(new Uri(web.Address + "/page.exe"), null, shares, CancellationToken.None));
        await Assert.ThrowsAsync<HttpRequestException>(() => updater.Download(new Uri(web.Address + "/none.exe"), null, shares, CancellationToken.None));
        updater.CleanUp();
        await Assert.That(Directory.Exists(folder)).IsFalse();

        await Assert.That(updater.CanInstall(new Uri("https://dl.example/a.exe"))).IsTrue();
        await Assert.That(updater.CanInstall(new Uri("http://dl.example/a.exe"))).IsFalse();
        await Assert.That(updater.CanInstall(new Uri("https://dl.example/a.zip"))).IsFalse();
    }

    private sealed class Shares : IProgress<double>
    {
        public double Last { get; private set; }

        public void Report(double value)
        {
            Last = value;
        }
    }

    [Test]
    public async Task KeepsTheAccountUnreadable()
    {
        var folder = Path.Combine(Path.GetTempPath(), "goodping-" + Guid.NewGuid().ToString("N"));
        var answer = Samples.Answer();
        Settings.Load(folder).SaveAccount(answer);
        var settings = Settings.Load(folder);
        await Assert.That(settings.LoadAccount()).IsEqualTo(answer);
        if (OperatingSystem.IsWindows())
        {
            var data = Encoding.UTF8.GetString(Convert.FromBase64String(settings.Account!));
            await Assert.That(data.Contains("server.example")).IsFalse();
        }
        settings.SaveAccount(null);
        await Assert.That(Settings.Load(folder).LoadAccount()).IsNull();
    }

    [Test]
    public async Task StartsAgainFromADamagedFile()
    {
        var folder = Directory.CreateTempSubdirectory("goodping-").FullName;
        await File.WriteAllTextAsync(Path.Combine(folder, "settings.json"), "{\"Tun\":");
        await Assert.That(Settings.Load(folder).SystemProxy).IsTrue();
    }

    [Test]
    public async Task WritesTheXrayConfig()
    {
        var config = JsonNode.Parse(CoreConfig.Xray(new Server(false, "a", Samples.Config("vip")), 10909))!;
        await Assert.That(config["inbounds"]!.AsArray().Count).IsEqualTo(1);
        await Assert.That((int)config["inbounds"]![0]!["port"]!).IsEqualTo(10909);
        await Assert.That((string)config["outbounds"]![0]!["settings"]!["address"]!).IsEqualTo("server.example");
        await Assert.That(config["remarks"]).IsNull();
    }

    [Test]
    public async Task FindsTheDomains()
    {
        await Assert.That(string.Join(",", CoreConfig.Domains(new Server(false, "a", Samples.Config("vip"))))).IsEqualTo("server.example");
        await Assert.That(CoreConfig.Domains(new Server(false, "a", Samples.Config("vip", address: "1.2.3.4"))).Length).IsEqualTo(0);
    }

    [Test]
    public async Task WritesNumbersInPersian()
    {
        await Assert.That(Texts.Size(42L << 30)).IsEqualTo(("۴۲", "گیگ"));
        await Assert.That(Texts.Size((long)(3.57 * (1L << 30)))).IsEqualTo(("۳٫۵", "گیگ"));
        await Assert.That(Texts.Size(512L << 20)).IsEqualTo(("۵۱۲", "مگ"));
        await Assert.That(Texts.Size(0)).IsEqualTo(("۰", "مگ"));
        await Assert.That(Texts.Date(Samples.Now.ToUnixTimeSeconds())).IsEqualTo("۱ دی ۱۴۰۵");
    }
}

/// <summary>A small web server, which gets the path with its query.</summary>
internal sealed class Web : IDisposable
{
    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);

    public string Address => $"http://127.0.0.1:{((IPEndPoint)_listener.LocalEndpoint).Port}";

    public Web(Func<string, (int Status, string Body)> answer)
    {
        _listener.Start();
        _ = Task.Run(async () =>
        {
            while (true)
            {
                using var client = await _listener.AcceptTcpClientAsync();
                using var stream = client.GetStream();
                using var reader = new StreamReader(stream);
                var first = await reader.ReadLineAsync() ?? "";
                while (!string.IsNullOrEmpty(await reader.ReadLineAsync()))
                {
                    // The headers of the request.
                }
                var (status, body) = answer(first.Split(' ')[1]);
                var data = Encoding.UTF8.GetBytes(body);
                await stream.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 {status} X\r\nContent-Length: {data.Length}\r\nConnection: close\r\n\r\n"));
                await stream.WriteAsync(data);
            }
        });
    }

    public void Dispose()
    {
        _listener.Stop();
    }
}
