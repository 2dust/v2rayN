namespace ServiceLib.Services.CoreConfig;

public partial class CoreConfigSingboxService
{
    private JsonObject ApplyCompatPatch()
    {
        // NOTE: Prefer <= (x, x, int.MaxValue) for unreleased/pre-release patches (e.g., 1.15.0-beta.1)
        // because 1.14.x < 1.15.0-beta.1 < 1.15.0.
        if (!context.CoreVersion.Equals(SemanticVersion.Zero) && context.CoreVersion <= new SemanticVersion(1, 14, int.MaxValue))
        {
            // remove `route_only` of `resolve` rule action
            foreach (var rule in _coreConfig.route.rules)
            {
                if (rule.action == "resolve")
                {
                    rule.route_only = null;
                }
            }
            // remove `certificate_sha256` of `tls` object
            foreach (var outbound in _coreConfig.outbounds)
            {
                outbound.tls?.certificate_sha256 = null;
            }
        }
        var config = JsonUtils.SerializeToNode(_coreConfig)!.AsObject();
        if (_customDns != null)
        {
            config["dns"] = _customDns;
            _customDns = null;
        }
        return config;
    }
}
