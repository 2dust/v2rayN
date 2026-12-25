namespace ServiceLib.Services.CoreConfig;

public partial class CoreConfigSingboxService
{
    private JsonObject ApplyCompatPatch(JsonObject coreConfigObject)
    {
        if (context.CoreVersion < new SemanticVersion(1, 15, 0))
        {
            // remove `route_only` of `resolve` rule action
            foreach (var ruleNode in coreConfigObject["routing"]?.AsObject()?["rules"]?.AsArray() ?? [])
            {
                if (ruleNode is JsonObject ruleObject
                    && ruleObject.TryGetPropertyValue("action", out var actionNode)
                    && actionNode is JsonValue actionValue
                    && actionValue.TryGetValue<string>(out var actionString)
                    && actionString == "resolve")
                {
                    ruleObject.Remove("route_only");
                }
            }
            // remove `certificate_sha256` of `tls` object
            foreach (var outboundNode in coreConfigObject["outbounds"]?.AsArray() ?? [])
            {
                if (outboundNode is JsonObject outboundObject
                    && outboundObject.TryGetPropertyValue("tls", out var tlsNode)
                    && tlsNode is JsonObject tlsObject)
                {
                    tlsObject.Remove("certificate_sha256");
                }
            }
        }
        return coreConfigObject;
    }
}
