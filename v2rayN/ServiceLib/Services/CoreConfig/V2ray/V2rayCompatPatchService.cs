namespace ServiceLib.Services.CoreConfig;

public partial class CoreConfigV2rayService
{
    private JsonObject ApplyCompatPatch()
    {
        if (context.CoreVersion.Equals(SemanticVersion.Zero))
        {
            return (JsonUtils.SerializeToNode(_coreConfig) as JsonObject)!;
        }
        if (context.CoreVersion < new SemanticVersion(26, 12, 22))
        {
            // blackhole <-> freedom with firewall
            var index = _coreConfig.outbounds.FindIndex(x => x.protocol == "freedom" && x.tag == "block");
            if (index != -1)
            {
                _coreConfig.outbounds[index] = new()
                {
                    tag = "block",
                    protocol = "blackhole",
                };
            }
        }
        var coreConfigObject = (JsonUtils.SerializeToNode(_coreConfig) as JsonObject)!;
        // Apply migrations to fields that have been removed or renamed in the C# model
        // do nothing for now
        return coreConfigObject;
    }
}
