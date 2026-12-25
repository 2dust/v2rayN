namespace ServiceLib.Services.CoreConfig;

public partial class CoreConfigV2rayService
{
    private JsonObject ApplyCompatPatch(JsonObject coreConfigObject)
    {
        if (context.CoreVersion < new SemanticVersion(26, 12, 22))
        {
            // blackhole <-> freedom with firewall
            var firewallFreedomObject = coreConfigObject["outbounds"]?.AsArray()?.FirstOrDefault(x =>
                x?["protocol"]?.GetValue<string>() == "freedom" &&
                x?["tag"]?.GetValue<string>() == "block") as JsonObject;
            var index = coreConfigObject["outbounds"]?.AsArray()?.IndexOf(firewallFreedomObject) ?? -1;
            if (index != -1)
            {
                coreConfigObject["outbounds"]?.AsArray()?.RemoveAt(index);
                var newBlackholeObject = new JsonObject
                {
                    ["tag"] = "block",
                    ["protocol"] = "blackhole",
                };
                coreConfigObject["outbounds"]?.AsArray()?.Insert(index, newBlackholeObject);
            }
        }
        return coreConfigObject;
    }
}
