namespace ServiceLib.Tests.Services;

[NotInParallel]
public class UpdateServiceCoreVersionTests
{
    [Test]
    [Arguments(ECoreType.Xray)]
    [Arguments(ECoreType.mihomo)]
    [Arguments(ECoreType.sing_box)]
    public async Task CheckHasUpdateOnly_FailedVersionProbe_DoesNotOfferAnUpdate(ECoreType type)
    {
        var core = CoreInfoManager.Instance.GetCoreInfo(type)!;
        var versionArg = core.VersionArg;
        try
        {
            // Make the version probe throw without starting a real core.
            core.VersionArg = string.Empty;
            var result = await CheckAsync(type);

            await result.Success.Should().BeFalse();
            await result.Version.Should().BeNull();
            await result.Msg.Should().BeEqualTo($"CoreInfo not found or VersionArg is empty for coreType: {type}");
        }
        finally
        {
            core.VersionArg = versionArg;
        }
    }

    [Test]
    public async Task CheckHasUpdateOnly_MissingCore_StillOffersInstallation()
    {
        var core = CoreInfoManager.Instance.GetCoreInfo(ECoreType.Xray)!;
        var executables = core.CoreExes;
        try
        {
            core.CoreExes = [];
            var result = await CheckAsync(ECoreType.Xray);

            await result.Success.Should().BeTrue();
            await result.Version!.Equals(new SemanticVersion(26, 12, 22)).Should().BeTrue();
        }
        finally
        {
            core.CoreExes = executables;
        }
    }

    [Test]
    public async Task RefreshCoreVersion_DefaultModeKeepsTheFallbackForExplicitDownloads()
    {
        var manager = new CoreInfoManager();
        manager.GetCoreInfo(ECoreType.Xray)!.VersionArg = string.Empty;

        var version = await manager.RefreshCoreVersion(ECoreType.Xray);

        await version.Equals(SemanticVersion.Zero).Should().BeTrue();
    }

    private static async Task<UpdateResult> CheckAsync(ECoreType type)
    {
        var config = new Config { GuiItem = new GUIItem() };
        await CertPemManager.Instance.Init(config);
        using var download = new DownloadService { Handler = new LatestReleaseHandler(), DisposeHandler = true };
        var service = new UpdateService(download, config, (_, _) => Task.CompletedTask);
        return await service.CheckHasUpdateOnly(type, false);
    }

    private sealed class LatestReleaseHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.RequestUri!.AbsolutePath.EndsWith("/info/refs", StringComparison.Ordinal))
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("001e# service=git-upload-pack\n"
                        + "0000"
                        + "0044aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa refs/tags/v1.2.0\n"),
                    RequestMessage = request,
                });
            }

            request.RequestUri = new Uri("https://example.com/releases/tag/v26.12.22");
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { RequestMessage = request });
        }
    }
}
