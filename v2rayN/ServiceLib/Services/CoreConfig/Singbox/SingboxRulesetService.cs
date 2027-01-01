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
        const string geosite = "geosite";
        const string geoip = "geoip";
        var ruleSets = new List<string>();

        static void ConvertRules(IEnumerable<Rule4Sbox>? rules, List<string> ruleSets)
        {
            if (rules == null)
            {
                return;
            }

            foreach (var rule in rules)
            {
                if (rule.geosite is { Count: > 0 })
                {
                    rule.rule_set ??= [];
                    rule.rule_set.AddRange(rule.geosite.Select(t => $"{geosite}-{t}"));
                    rule.geosite = null;
                }
                if (rule.geoip is { Count: > 0 })
                {
                    rule.rule_set ??= [];
                    rule.rule_set.AddRange(rule.geoip.Select(t => $"{geoip}-{t}"));
                    rule.geoip = null;
                }
                AddRuleSets(ruleSets, rule.rule_set);

                if (rule.rules is { Count: > 0 })
                {
                    ConvertRules(rule.rules, ruleSets);
                }
            }
        }

        // Convert route and DNS geosite/geoip fields (including nested logical rules) to rule_set.
        ConvertRules(_coreConfig.route.rules, ruleSets);
        ConvertRules(_coreConfig.dns?.rules, ruleSets);
        ruleSets.AddRange(DnsSettingsUtils.GetRuleSets(_customDns?["rules"] as JsonArray));

        //load custom ruleset file
        List<Ruleset4Sbox> customRulesets = [];

        var routing = context.RoutingItem;
        if (routing?.CustomRulesetPath4Singbox.IsNotEmpty() == true)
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
