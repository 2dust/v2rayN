namespace ServiceLib.Tests.CoreConfig.Singbox;

/// <summary>
/// Helpers shared by the generated-config tests of the sing-box core.
/// </summary>
public abstract class CoreConfigSingboxServiceTestsBase
{
    protected static SingboxConfig GenerateConfig(CoreConfigContext context)
    {
        var result = new CoreConfigSingboxService(context).GenerateClientConfigContent();
        if (result.Success != true)
        {
            throw new InvalidOperationException(result.Msg ?? "config generation failed");
        }
        return JsonUtils.Deserialize<SingboxConfig>(result.Data!.ToString())!;
    }
}
