namespace ServiceLib.Handler;

public class SubscriptionHandler
{
    private readonly Config _config;
    private readonly bool _blProxy;
    private readonly Func<bool, string, Task>? _updateFunc;
    private readonly Func<Func<Task>, CancellationToken, Task>? _runMutation;

    public SubscriptionHandler(
        Config config,
        bool blProxy,
        Func<bool, string, Task> updateFunc)
        : this(config, blProxy, updateFunc, null)
    {
    }

    public SubscriptionHandler(
        Config config,
        bool blProxy,
        Func<bool, string, Task> updateFunc,
        Func<Func<Task>, CancellationToken, Task>? runMutation)
    {
        _config = config;
        _blProxy = blProxy;
        _updateFunc = updateFunc;
        _runMutation = runMutation;
    }

    public async Task<bool> UpdateProcess(string subId)
    {
        return await UpdateProcess(subId.IsNullOrEmpty() ? [] : [subId]);
    }

    public async Task<bool> UpdateProcess(List<string> subIds)
    {
        return await UpdateProcessCore(subIds, CancellationToken.None);
    }

    public async Task<bool> UpdateProcess(List<string> subIds, CancellationToken cancellationToken)
    {
        return await UpdateProcessCore(subIds, cancellationToken);
    }

    private async Task<bool> UpdateProcessCore(List<string>? subIds, CancellationToken cancellationToken)
    {
        await _updateFunc?.Invoke(false, ResUI.MsgUpdateSubscriptionStart);
        var subItem = await ConfigDbQuery.SubscriptionSubItems();
        subIds = subIds?.Where(id => id.IsNotEmpty()).Distinct().ToList() ?? [];
        if (subIds is { Count: > 0 })
        {
            subItem = subItem?.Where(t => subIds.Contains(t.Id)).ToList();
        }

        if (subItem is not { Count: > 0 })
        {
            await _updateFunc?.Invoke(false, ResUI.MsgNoValidSubscription);
            return false;
        }

        if (cancellationToken.IsCancellationRequested)
        {
            return false;
        }

        try
        {
            await RunMutationAsync(
                async () => { await ConfigTextHandler.ResetDefaultServer(); },
                cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return false;
        }

        var successCount = 0;
        foreach (var item in subItem)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                break;
            }

            try
            {
                if (!IsValidSubscription(item))
                {
                    continue;
                }

                var hashCode = $"{item.Remarks}->";
                if (!item.Enabled)
                {
                    await _updateFunc?.Invoke(false, $"{hashCode}{ResUI.MsgSkipSubscriptionUpdate}");
                    continue;
                }

                using var processor = new SubscriptionHandlerProcessor(this, item);
                await _updateFunc?.Invoke(false, $"{hashCode}{ResUI.MsgStartGettingSubscriptions}");

                // Get all subscription content (main subscription + additional subscriptions)
                var result = await processor.DownloadAllSubscriptions(cancellationToken);

                // Process download result
                if (await ProcessDownloadResult(item, result, hashCode, cancellationToken))
                {
                    successCount++;
                }

                await _updateFunc?.Invoke(false, "-------------------------------------------------------");
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                var hashCode = $"{item.Remarks}->";
                Logging.SaveLog("UpdateSubscription", ex);
                await _updateFunc?.Invoke(false, $"{hashCode}{ResUI.MsgFailedImportSubscription}: {ex.Message}");
                await _updateFunc?.Invoke(false, "-------------------------------------------------------");
            }
        }

        var success = successCount > 0;
        await _updateFunc?.Invoke(success, $"{ResUI.MsgUpdateSubscriptionEnd}");
        return success;
    }

    private Task RunMutationAsync(Func<Task> mutation, CancellationToken cancellationToken)
    {
        return _runMutation is null
            ? mutation()
            : _runMutation(mutation, cancellationToken);
    }

    private async Task<int> RunMutationForResultAsync(Func<Task<int>> mutation, CancellationToken cancellationToken)
    {
        if (_runMutation is null)
        {
            return await mutation();
        }

        var result = 0;
        await _runMutation(async () => { result = await mutation(); }, cancellationToken);
        return result;
    }

    private bool IsValidSubscription(SubItem item)
    {
        var id = item.Id.TrimEx();
        var url = item.Url.TrimEx();

        if (!item.IsSubscription() || id.IsNullOrEmpty())
        {
            return false;
        }

        if (!url.StartsWith(Global.HttpsProtocol) && !url.StartsWith(Global.HttpProtocol))
        {
            return false;
        }

        return true;
    }

    private async Task<bool> ProcessDownloadResult(SubItem item, string result, string hashCode, CancellationToken cancellationToken)
    {
        if (result.IsNullOrEmpty())
        {
            await _updateFunc?.Invoke(false, $"{hashCode}{ResUI.MsgSubscriptionDecodingFailed}");
            return false;
        }

        await _updateFunc?.Invoke(false, $"{hashCode}{ResUI.MsgGetSubscriptionSuccessfully}");

        // If result is too short, display content directly
        if (result.Length < 99)
        {
            await _updateFunc?.Invoke(false, $"{hashCode}{result}");
        }

        await _updateFunc?.Invoke(false, $"{hashCode}{ResUI.MsgStartParsingSubscription}");

        // Re-check the subscription and commit its imported nodes in the same mutation.
        var stale = false;
        var ret = await RunMutationForResultAsync(
            async () =>
            {
                var current = await ConfigDbQuery.GetSubItem(item.Id);
                if (!IsSameSubscriptionForDownload(item, current))
                {
                    stale = true;
                    return 0;
                }
                return await ConfigDbHandler.AddBatchServers(result, item.Id, true);
            },
            cancellationToken);
        if (stale)
        {
            Logging.SaveLog(
                $"UpdateSubscription: Subscription {item.Id} changed or was removed during update; discarded downloaded content.");
            await _updateFunc?.Invoke(false, $"{hashCode}{ResUI.MsgFailedImportSubscription}");
            return false;
        }
        if (ret <= 0)
        {
            Logging.SaveLog("FailedImportSubscription");
            Logging.SaveLog(result);
        }

        // Update completion message
        await _updateFunc?.Invoke(false, ret > 0
            ? $"{hashCode}{ResUI.MsgUpdateSubscriptionEnd}"
            : $"{hashCode}{ResUI.MsgFailedImportSubscription}");

        return ret > 0;
    }

    private static bool IsSameSubscriptionForDownload(SubItem expected, SubItem? current)
    {
        return current is not null
            && string.Equals(current.Id, expected.Id, StringComparison.Ordinal)
            && current.SubItemType == expected.SubItemType
            && current.Enabled == expected.Enabled
            && string.Equals(current.Url, expected.Url, StringComparison.Ordinal)
            && string.Equals(current.MoreUrl, expected.MoreUrl, StringComparison.Ordinal)
            && string.Equals(current.UserAgent, expected.UserAgent, StringComparison.Ordinal)
            && string.Equals(current.RequestHeaders, expected.RequestHeaders, StringComparison.Ordinal)
            && string.Equals(current.Filter, expected.Filter, StringComparison.Ordinal)
            && string.Equals(current.ConvertTarget, expected.ConvertTarget, StringComparison.Ordinal)
            && string.Equals(current.PreResolver, expected.PreResolver, StringComparison.Ordinal)
            && current.PreSocksPort == expected.PreSocksPort
            && current.CustomCoreType == expected.CustomCoreType
            && string.Equals(current.PrevProfile, expected.PrevProfile, StringComparison.Ordinal)
            && string.Equals(current.NextProfile, expected.NextProfile, StringComparison.Ordinal);
    }

    private class SubscriptionHandlerProcessor : IDisposable
    {
        private readonly DownloadService[] _downloadServices;
        private readonly SubscriptionHandler _handler;
        private readonly SubItem _item;

        public SubscriptionHandlerProcessor(SubscriptionHandler handler, SubItem item)
        {
            _handler = handler;
            _item = item;
            _downloadServices = CreateDownloadHandler();
        }

        private DownloadService[] CreateDownloadHandler()
        {
            if (!HttpRequestHeadersHelper.TryParse(_item.RequestHeaders, out var requestHeaders))
            {
                throw new FormatException(ResUI.SubRequestHeadersInvalid);
            }

            var userAgent = _item.UserAgent.IsNullOrEmpty() ? Utils.GetVersion(false) : _item.UserAgent;
            //var proxyDownloadService = new DownloadService
            //{
            //    GetHandlerFunc = () =>
            //        HttpRequestHeadersHelper.CreateHandler(HttpClientHelper.Instance.ProxyHandler, userAgent, "*/*",
            //            requestHeaders),
            //};
            //var directDownloadService = new DownloadService
            //{
            //    GetHandlerFunc = () =>
            //        HttpRequestHeadersHelper.CreateHandler(HttpClientHelper.Instance.DirectHandler, userAgent, "*/*",
            //            requestHeaders),
            //};
            //return _handler._blProxy
            //    ? [
            //        proxyDownloadService,
            //    directDownloadService,
            //    ]
            //    : [
            //        directDownloadService,
            //    proxyDownloadService,
            //    ];
            var handler = HttpClientHelper.Instance.CreateFallbackHandler(_handler._blProxy, new(), ConfigTextHandler.GetLocalPort());
            var headersHandler = HttpRequestHeadersHelper.CreateHandler(handler, userAgent, "*/*", requestHeaders);
            return
            [
                new DownloadService
                {
                    Handler = headersHandler,
                    DisposeHandler = true,
                },
            ];
        }

        private async Task<string> DownloadSubscriptionContent(string url, CancellationToken cancellationToken)
        {
            //var result = await downloadServices[0].TryDownloadString(url);

            //// try other ways
            //if (result.IsNullOrEmpty())
            //{
            //    result = await downloadServices[1].TryDownloadString(url);
            //}
            foreach (var downloadService in _downloadServices)
            {
                var result = await downloadService.TryDownloadString(url, cancellationToken);
                if (!result.IsNullOrEmpty())
                {
                    return result;
                }
            }

            return string.Empty;
        }

        public async Task<string> DownloadAllSubscriptions(CancellationToken cancellationToken)
        {
            // Download main subscription content
            var result = await DownloadMainSubscription(cancellationToken);

            // Process additional subscription links (if any)
            if (_item.ConvertTarget.IsNullOrEmpty() && _item.MoreUrl.TrimEx().IsNotEmpty())
            {
                result = await DownloadAdditionalSubscriptions(result, cancellationToken);
            }

            return result;
        }

        private async Task<string> DownloadMainSubscription(CancellationToken cancellationToken)
        {
            // Prepare subscription URL and download directly
            var url = Utils.GetPunycode(_item.Url.TrimEx());

            // If conversion is needed
            if (_item.ConvertTarget.IsNotEmpty())
            {
                var subConvertUrl = _handler._config.GuiItem.SubConvertUrl.IsNullOrEmpty()
                    ? Global.SubConvertUrls.FirstOrDefault()
                    : _handler._config.GuiItem.SubConvertUrl;

                url = string.Format(subConvertUrl!, Utils.UrlEncode(url));

                if (!url.Contains("target="))
                {
                    url += $"&target={_item.ConvertTarget}";
                }

                if (!url.Contains("config="))
                {
                    url += $"&config={Global.SubConvertConfig.FirstOrDefault()}";
                }
            }

            // Download and return result directly
            return await DownloadSubscriptionContent(url, cancellationToken);
        }

        private async Task<string> DownloadAdditionalSubscriptions(string mainResult, CancellationToken cancellationToken)
        {
            var result = mainResult;

            // If main subscription result is Base64 encoded, decode it first
            if (result.IsNotEmpty() && Utils.IsBase64String(result))
            {
                result = Utils.Base64Decode(result);
            }

            // Process additional URL list
            var lstUrl = _item.MoreUrl.TrimEx().Split(",") ?? [];
            foreach (var it in lstUrl)
            {
                var url2 = Utils.GetPunycode(it);
                if (url2.IsNullOrEmpty())
                {
                    continue;
                }

                var additionalResult = await DownloadSubscriptionContent(url2, cancellationToken);

                if (additionalResult.IsNotEmpty())
                {
                    // Process additional subscription results, add to main result
                    if (Utils.IsBase64String(additionalResult))
                    {
                        result += Environment.NewLine + Utils.Base64Decode(additionalResult);
                    }
                    else
                    {
                        result += Environment.NewLine + additionalResult;
                    }
                }
            }

            return result;
        }

        public void Dispose()
        {
            foreach (var downloadService in _downloadServices)
            {
                downloadService.Dispose();
            }
        }
    }
}
