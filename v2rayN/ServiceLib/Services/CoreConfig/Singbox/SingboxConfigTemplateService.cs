namespace ServiceLib.Services.CoreConfig;

public partial class CoreConfigSingboxService
{
    private JsonObject ApplyCustomOutboundReplace(JsonObject coreConfigObject)
    {
        var coreConfigOutboundsNode = coreConfigObject["outbounds"] as JsonArray ?? [];
        ReplaceCustomOutbounds(_coreConfig.outbounds, coreConfigOutboundsNode);
        coreConfigObject!["outbounds"] = coreConfigOutboundsNode;
        var coreConfigEndpointsNode = coreConfigObject["endpoints"] as JsonArray ?? [];
        ReplaceCustomOutbounds(_coreConfig.endpoints, coreConfigEndpointsNode);
        if (coreConfigEndpointsNode.Count > 0)
        {
            coreConfigObject["endpoints"] = coreConfigEndpointsNode;
        }
        else
        {
            coreConfigObject.Remove("endpoints");
        }
        return coreConfigObject;

        void ReplaceCustomOutbounds(IReadOnlyList<BaseServer4Sbox>? source, JsonArray jsonArrayOutbounds)
        {
            foreach (var outbound in source ?? [])
            {
                if (!context.CustomOutboundMap.TryGetValue(outbound, out var customOutboundIndex))
                {
                    continue;
                }
                var outboundTag = outbound.tag;
                var outboundDetour = outbound.detour ?? string.Empty;
                var outboundBindInterface = outbound.bind_interface ?? string.Empty;
                var customOutboundContent = context.CustomOutboundContent[customOutboundIndex];
                var containTagPlaceholder = customOutboundContent.Contains("{{tag}}");
                var containDetourPlaceholder = customOutboundContent.Contains("{{detour}}");
                var containBindInterfacePlaceholder = customOutboundContent.Contains("{{interface}}");
                customOutboundContent = customOutboundContent.Replace("{{tag}}", outboundTag);
                customOutboundContent = customOutboundContent.Replace("{{detour}}", outboundDetour);
                customOutboundContent = customOutboundContent.Replace("{{interface}}", outboundBindInterface);
                var customOutboundNode = JsonUtils.ParseJson(customOutboundContent);

                JsonObject customOutboundObj;
                JsonObject customOutboundDialingObj;
                if (customOutboundNode is JsonArray jsonArray)
                {
                    // NOTE: When the custom outbound definition is an array,
                    // treat it as an outbound proxy chain:
                    // apply outbound-level settings (such as the tag) to the first element,
                    // and apply dialing settings (such as the detour) to the last element.
                    if (jsonArray.Count == 0
                        || jsonArray[0] is not JsonObject firstObj
                        || jsonArray[^1] is not JsonObject lastObj)
                    {
                        continue;
                    }
                    customOutboundObj = firstObj;
                    customOutboundDialingObj = lastObj;
                }
                else if (customOutboundNode is JsonObject jsonObject)
                {
                    customOutboundObj = jsonObject;
                    customOutboundDialingObj = jsonObject;
                }
                else
                {
                    continue;
                }

                if (!containTagPlaceholder)
                {
                    customOutboundObj["tag"] = outboundTag;
                }
                if (!containDetourPlaceholder && !outboundDetour.IsNullOrEmpty())
                {
                    customOutboundDialingObj["detour"] = outboundDetour;
                }
                if (!containBindInterfacePlaceholder && !outboundBindInterface.IsNullOrEmpty())
                {
                    customOutboundDialingObj["bind_interface"] = outboundBindInterface;
                }

                var index = jsonArrayOutbounds
                    .Select((node, idx) => new { node, idx })
                    .FirstOrDefault(x => x.node?["tag"]?.ToString() == outboundTag)?.idx ?? -1;
                if (index == -1)
                {
                    continue;
                }
                if (customOutboundNode is JsonArray customOutboundArray)
                {
                    jsonArrayOutbounds.RemoveAt(index);
                    foreach (var item in customOutboundArray)
                    {
                        jsonArrayOutbounds.Insert(index++, item?.DeepClone());
                    }
                }
                else
                {
                    jsonArrayOutbounds[index] = customOutboundObj;
                }
            }
        }
    }

    private JsonObject ApplyFullConfigTemplate(JsonObject coreConfigObject)
    {
        var config = MergeFullConfigTemplate(coreConfigObject);
        if (context.MihomoDnsListener != null || context.PassThroughDns)
        {
            CoreConfigClashService.ApplyHelperDns(context, config);
        }
        return config;
    }

    private JsonObject MergeFullConfigTemplate(JsonObject coreConfigObject)
    {
        var fullConfigTemplate = context.FullConfigTemplate;
        if (fullConfigTemplate is not { Enabled: true })
        {
            return coreConfigObject;
        }

        var fullConfigTemplateItem = context.IsTunEnabled ? fullConfigTemplate.TunConfig : fullConfigTemplate.Config;
        if (fullConfigTemplateItem.IsNullOrEmpty())
        {
            return coreConfigObject;
        }

        if (JsonNode.Parse(fullConfigTemplateItem) is not JsonObject fullConfigTemplateObject)
        {
            return coreConfigObject;
        }

        // Process outbounds
        var customOutboundsNode = fullConfigTemplateObject["outbounds"] as JsonArray ?? [];
        var coreConfigOutboundsNode = coreConfigObject["outbounds"] as JsonArray ?? [];
        foreach (var outbound in coreConfigOutboundsNode)
        {
            if (outbound["type"]?.ToString()?.ToLower() is "direct" or "block")
            {
                if (fullConfigTemplate.AddProxyOnly == true)
                {
                    continue;
                }
            }
            if (outbound["detour"] is null && !fullConfigTemplate.ProxyDetour.IsNullOrEmpty() && !Utils.IsPrivateNetwork(outbound["server"]?.ToString() ?? string.Empty))
            {
                outbound["detour"] = fullConfigTemplate.ProxyDetour;
            }
            customOutboundsNode.Add(JsonUtils.DeepCopy(outbound));
        }
        fullConfigTemplateObject["outbounds"] = customOutboundsNode;

        // Process endpoints
        var coreConfigEndpointsNode = coreConfigObject["endpoints"] as JsonArray ?? [];
        if (coreConfigEndpointsNode is { Count: > 0 })
        {
            var customEndpointsNode = fullConfigTemplateObject["endpoints"] as JsonArray ?? [];
            foreach (var endpoint in coreConfigEndpointsNode)
            {
                if (endpoint["detour"] is null && !fullConfigTemplate.ProxyDetour.IsNullOrEmpty())
                {
                    endpoint["detour"] = fullConfigTemplate.ProxyDetour;
                }
                customEndpointsNode.Add(JsonUtils.DeepCopy(endpoint));
            }
            fullConfigTemplateObject["endpoints"] = customEndpointsNode;
        }

        return fullConfigTemplateObject;
    }

    private void ApplyOutboundBindInterface()
    {
        var bindInterface = NetworkUtils.GetRealBindInterfaceName(_config.CoreBasicItem.BindInterface);
        if (bindInterface.IsNullOrEmpty())
        {
            return;
        }
        foreach (var outbound in _coreConfig.outbounds ?? [])
        {
            outbound.bind_interface = ShouldBindNet(outbound) ? bindInterface : null;
        }
    }

    private void ApplyOutboundSendThrough()
    {
        var sendThrough = _config.CoreBasicItem.SendThrough?.TrimEx();
        if (sendThrough.IsNullOrEmpty())
        {
            return;
        }

        foreach (var outbound in _coreConfig.outbounds ?? [])
        {
            outbound.inet4_bind_address = ShouldBindNet(outbound) ? sendThrough : null;
        }
    }

    private static bool ShouldBindNet(Outbound4Sbox outbound)
    {
        if (outbound.type is "direct" or "block" or "dns" or "selector" or "urltest")
        {
            return false;
        }

        if (!outbound.detour.IsNullOrEmpty())
        {
            return false;
        }

        var outboundAddress = outbound.server ?? string.Empty;

        if (outboundAddress.Equals("localhost", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        return !IPAddress.TryParse(outboundAddress, out var address) || !IPAddress.IsLoopback(address);
    }
}
