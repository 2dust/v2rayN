using ServiceLib.Tests.CoreConfig;

namespace ServiceLib.Tests.Manager;

[NotInParallel]
public class TaskManagerSubscriptionTests
{
    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task AutoUpdate_ShouldKeepChangesMadeWhileUpdating(bool delete)
    {
        TestDatabase.Initialize();
        var config = CoreConfigTestFactory.CreateConfig();
        CoreConfigTestFactory.BindAppManagerConfig(config);
        await CertPemManager.Instance.Init(config);

        var id = $"sub-{Guid.NewGuid():N}";
        const string editedUrl = "http://127.0.0.1:9/edited";
        var (server, url) = StartServer(async _ =>
        {
            // The user edits or deletes the subscription while its content is downloading.
            if (delete)
            {
                await ConfigDbHandler.DeleteSubItem(id);
            }
            else if (await ConfigDbQuery.GetSubItem(id) is { } current)
            {
                current.Url = editedUrl;
                await ConfigDbHandler.AddSubItem(current);
            }
            return (200, "trojan://secret@127.0.0.1:443#node");
        });
        try
        {
            await SQLiteHelper.Instance.ReplaceAsync(new SubItem
            {
                Id = id,
                Remarks = id,
                Url = $"{url}/original",
                SubItemType = ESubItemType.Subscription,
                Enabled = true,
                AutoUpdateInterval = 1,
            });

            await RunSubscriptionTaskAsync(config);

            var updated = await ConfigDbQuery.GetSubItem(id);
            if (delete)
            {
                await updated.Should().BeNull();
            }
            else
            {
                await updated!.Url.Should().BeEqualTo(editedUrl);
                await (updated.UpdateTime > 0).Should().BeTrue();
            }
        }
        finally
        {
            server.Close();
            await ConfigDbHandler.DeleteSubItem(id);
            await ConfigDbHandler.RemoveServersViaSubid(id, false);
        }
    }

    private static async Task RunSubscriptionTaskAsync(Config config)
    {
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        var manager = new TaskManager();
        Func<bool, string, Task> update = (_, _) => Task.CompletedTask;
        typeof(TaskManager).GetField("_config", flags)!.SetValue(manager, config);
        typeof(TaskManager).GetField("_updateFunc", flags)!.SetValue(manager, update);
        await (Task)typeof(TaskManager).GetMethod("UpdateTaskRunSubscription", flags)!.Invoke(manager, null)!;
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
