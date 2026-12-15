namespace ServiceLib.Services.CoreConfig;

public partial class CoreConfigSingboxService
{
    private void ConvertGeo2Ruleset()
    {
        static void AddRuleSets(List<string> ruleSets, List<string>? rule_set)
        {
            if (rule_set != null)
            {
                ruleSets.AddRange(rule_set);
            }
        }
        var geosite = "geosite";
        var geoip = "geoip";
        var ruleSets = new List<string>();

        // Convert geosite/geoip to rule_set at every nesting level. Logical rules
        // keep their conditions in sub-rules (e.g. a routing rule combining a
        // geosite domain with a geoip address), and sing-box >= 1.12 rejects any
        // leftover geosite/geoip field, top-level or nested alike.
        void ConvertRule(Rule4Sbox rule)
        {
            if (rule.geosite?.Count > 0)
            {
                rule.rule_set ??= [];
                rule.rule_set.AddRange(rule.geosite.Select(t => $"{geosite}-{t}"));
                rule.geosite = null;
            }
            if (rule.geoip?.Count > 0)
            {
                rule.rule_set ??= [];
                rule.rule_set.AddRange(rule.geoip.Select(t => $"{geoip}-{t}"));
                rule.geoip = null;
            }
            AddRuleSets(ruleSets, rule.rule_set);
            foreach (var subRule in rule.rules ?? [])
            {
                ConvertRule(subRule);
            }
        }

        foreach (var rule in _coreConfig.route.rules ?? [])
        {
            ConvertRule(rule);
        }
        foreach (var rule in _coreConfig.dns?.rules ?? [])
        {
            ConvertRule(rule);
        }

        //load custom ruleset file
        List<Ruleset4Sbox> customRulesets = [];

        var routing = context.RoutingItem;
        if (routing.CustomRulesetPath4Singbox.IsNotEmpty())
        {
            var result = EmbedUtils.LoadResource(routing.CustomRulesetPath4Singbox);
            if (result.IsNotEmpty())
            {
                customRulesets = (JsonUtils.Deserialize<List<Ruleset4Sbox>>(result) ?? [])
                    .Where(t => t.tag != null)
                    .Where(t => t.type != null)
                    .Where(t => t.format != null)
                    .ToList();
            }
        }

        //Local srs files address
        var localSrss = Utils.GetBinPath("srss");

        //Add ruleset srs
        _coreConfig.route.rule_set = [];
        var containRemoteRuleset = false;
        foreach (var item in new HashSet<string>(ruleSets))
        {
            if (item.IsNullOrEmpty())
            { continue; }
            var customRuleset = customRulesets.FirstOrDefault(t => t.tag != null && t.tag.Equals(item));
            if (customRuleset is null)
            {
                if (SrsFileHelper.TryGetManagedSrsPath(localSrss, item, out var pathSrs) && File.Exists(pathSrs))
                {
                    customRuleset = new()
                    {
                        type = "local",
                        format = "binary",
                        tag = item,
                        path = pathSrs,
                    };
                }
                else
                {
                    containRemoteRuleset = true;

                    var srsUrl = string.IsNullOrEmpty(_config.RoutingBasicItem.SrsSourceUrl)
                        ? Global.SingboxRulesetUrl
                        : _config.RoutingBasicItem.SrsSourceUrl;

                    customRuleset = new()
                    {
                        type = "remote",
                        format = "binary",
                        tag = item,
                        url = string.Format(srsUrl, item.StartsWith(geosite) ? geosite : geoip, item),
                        http_client = Global.SingboxSrsDownloadHttpClientTag,
                    };
                }
            }
            _coreConfig.route.rule_set.Add(customRuleset);
        }

        if (containRemoteRuleset)
        {
            _coreConfig.http_clients ??= [];
            _coreConfig.http_clients.Add(new()
            {
                tag = Global.SingboxSrsDownloadHttpClientTag,
                detour = Global.ProxyTag,
            });
        }
    }
}
