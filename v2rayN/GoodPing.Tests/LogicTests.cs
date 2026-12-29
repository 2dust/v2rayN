using System.Net;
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
    [Arguments("https://api.example.com", "https://api.example.com/sub?info=0&email=a%26b")]
    [Arguments("api.example.com/", "https://api.example.com/sub?info=0&email=a%26b")]
    [Arguments("http://1.2.3.4:8080", "http://1.2.3.4:8080/sub?info=0&email=a%26b")]
    [Arguments("http://1.2.3.4:8080/sub?email=USERNAME", "http://1.2.3.4:8080/sub?info=0&email=a%26b")]
    [Arguments("", null)]
    public async Task FindsTheLink(string address, string? link)
    {
        await Assert.That(Api.Link(address, "a&b")?.AbsoluteUri).IsEqualTo(link);
    }

    [Test]
    public async Task AsksTheApi()
    {
        var answer = Samples.Answer();
        using var web = new Web(user => user == "ali4821"
            ? (200, $"Subscription-Userinfo: {answer.UserInfo}\r\n", answer.Body)
            : user == "strange" ? (200, "", "<html>not the API</html>") : (404, "", ""));
        var api = new Api(web.Address);

        await Assert.That(await api.Get("ali4821", null, CancellationToken.None)).IsEqualTo(answer);
        var error = await Assert.ThrowsAsync<ApiException>(() => api.Get("nobody", null, CancellationToken.None));
        await Assert.That(error!.Error).IsEqualTo(ApiError.UnknownUser);
        error = await Assert.ThrowsAsync<ApiException>(() => api.Get("strange", null, CancellationToken.None));
        await Assert.That(error!.Error).IsEqualTo(ApiError.Unreachable);
        error = await Assert.ThrowsAsync<ApiException>(() => new Api("http://127.0.0.1:1").Get("a", null, CancellationToken.None));
        await Assert.That(error!.Error).IsEqualTo(ApiError.Unreachable);
        error = await Assert.ThrowsAsync<ApiException>(() => new Api("").Get("a", null, CancellationToken.None));
        await Assert.That(error!.Error).IsEqualTo(ApiError.NoAddress);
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

/// <summary>A small web server that answers /sub?email=.</summary>
internal sealed class Web : IDisposable
{
    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);

    public string Address => $"http://127.0.0.1:{((IPEndPoint)_listener.LocalEndpoint).Port}";

    public Web(Func<string, (int Status, string Headers, string Body)> answer)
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
                var (status, headers, body) = answer(first.Split(' ')[1].Split("email=")[^1]);
                var data = Encoding.UTF8.GetBytes(body);
                await stream.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 {status} X\r\n{headers}Content-Length: {data.Length}\r\nConnection: close\r\n\r\n"));
                await stream.WriteAsync(data);
            }
        });
    }

    public void Dispose()
    {
        _listener.Stop();
    }
}
