using ServiceLib.Tests.CoreConfig;

namespace ServiceLib.Tests.Services;

[NotInParallel]
public class UpdateServiceGeoTests
{
    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task UpdateGeoFileAll_ShouldInstallDownloadedFilesAndReportSuccessOnlyWithoutErrors(bool oneFileMissing)
    {
        TestDatabase.Initialize();
        SQLiteHelper.Instance.CreateTable<RoutingItem>();
        SQLiteHelper.Instance.CreateTable<DNSItem>();
        var config = CoreConfigTestFactory.CreateConfig();
        CoreConfigTestFactory.BindAppManagerConfig(config);
        await CertPemManager.Instance.Init(config);

        var (server, url) = StartServer(path => Task.FromResult(
            oneFileMissing && path == "/geosite-google.srs" ? (404, "missing") : (200, $"new {path}")));
        config.RoutingBasicItem.GeoSourceUrl = url + "/{0}.dat";
        config.RoutingBasicItem.SrsSourceUrl = url + "/{1}.srs";

        string[] targets =
        [
            Utils.GetBinPath("geoip.dat"),
            Utils.GetBinPath("geosite.dat"),
            Path.Combine(Utils.GetBinPath("srss"), "geosite-cn.srs"),
            Path.Combine(Utils.GetBinPath("srss"), "geosite-google.srs"),
        ];
        var backups = targets.Select(path => File.Exists(path) ? File.ReadAllBytes(path) : null).ToArray();
        var messages = new ConcurrentQueue<(bool Success, string Message)>();
        try
        {
            Directory.CreateDirectory(Utils.GetBinPath("srss"));
            foreach (var target in targets)
            {
                await File.WriteAllTextAsync(target, "old");
            }

            using var downloadService = new DownloadService();
            await new UpdateService(downloadService, config, (success, message) =>
            {
                messages.Enqueue((success, message));
                return Task.CompletedTask;
            }).UpdateGeoFileAll();

            await (await File.ReadAllTextAsync(targets[0])).Should().BeEqualTo("new /geoip.dat");
            await (await File.ReadAllTextAsync(targets[1])).Should().BeEqualTo("new /geosite.dat");
            await (await File.ReadAllTextAsync(targets[2])).Should().BeEqualTo("new /geosite-cn.srs");
            await (await File.ReadAllTextAsync(targets[3])).Should().BeEqualTo(oneFileMissing ? "old" : "new /geosite-google.srs");
            await messages.Any(item => item.Success).Should().BeEqualTo(!oneFileMissing);
            await messages.Any(item => item.Message.Contains("404")).Should().BeEqualTo(oneFileMissing);
        }
        finally
        {
            server.Close();
            for (var i = 0; i < targets.Length; i++)
            {
                if (backups[i] is { } content)
                {
                    await File.WriteAllBytesAsync(targets[i], content);
                }
                else
                {
                    File.Delete(targets[i]);
                }
            }
        }
    }

    private static (HttpListener Listener, string Url) StartServer(Func<string, Task<(int Status, string Body)>> respond)
    {
        using var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        var url = $"http://127.0.0.1:{((IPEndPoint)probe.LocalEndpoint).Port}";
        probe.Stop();

        var listener = new HttpListener();
        listener.Prefixes.Add($"{url}/");
        listener.Start();
        _ = Task.Run(async () =>
        {
            while (true)
            {
                HttpListenerContext context;
                try
                {
                    context = await listener.GetContextAsync();
                }
                catch (Exception)
                {
                    return;
                }
                var (status, body) = await respond(context.Request.Url!.AbsolutePath);
                context.Response.StatusCode = status;
                context.Response.ContentLength64 = body.Length;
                if (context.Request.HttpMethod != "HEAD")
                {
                    await context.Response.OutputStream.WriteAsync(Encoding.ASCII.GetBytes(body));
                }
                context.Response.Close();
            }
        });
        return (listener, url);
    }
}
