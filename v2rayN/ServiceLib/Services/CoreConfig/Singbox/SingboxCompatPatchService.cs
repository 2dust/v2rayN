namespace ServiceLib.Services.CoreConfig;

public partial class CoreConfigSingboxService
{
    private JsonObject ApplyCompatPatch()
    {
        if (context.CoreVersion.Equals(SemanticVersion.Zero))
        {
            return (JsonUtils.SerializeToNode(_coreConfig) as JsonObject)!;
        }
        // NOTE: Prefer <= (x, x, int.MaxValue) for unreleased/pre-release patches (e.g., 1.15.0-beta.1)
        // because 1.14.x < 1.15.0-beta.1 < 1.15.0.
        if (context.CoreVersion <= new SemanticVersion(1, 14, int.MaxValue))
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
        var coreConfigObject = (JsonUtils.SerializeToNode(_coreConfig) as JsonObject)!;
        // Apply migrations to fields that have been removed or renamed in the C# model
        // do nothing for now
        return coreConfigObject;
    }
}
