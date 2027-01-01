namespace ServiceLib.Services.CoreConfig;

public partial class CoreConfigSingboxService
{
    private void GenExperimental()
    {
        // A primary Mihomo process already owns the controller port and cache.db.
        var behindMihomo = context.ProtectCoreTypeList.Contains(ECoreType.mihomo);
        if (!behindMihomo)
        {
            _coreConfig.experimental ??= new Experimental4Sbox();
            _coreConfig.experimental.clash_api = new Clash_Api4Sbox()
            {
                external_controller = $"{Global.Loopback}:{AppManager.Instance.StatePort2}",
            };
        }

        if (_config.CoreBasicItem.EnableCacheFile4Sbox)
        {
            _coreConfig.experimental ??= new Experimental4Sbox();
            _coreConfig.experimental.cache_file = new CacheFile4Sbox()
            {
                enabled = true,
                path = Utils.GetBinPath(behindMihomo ? "sing-box-cache.db" : "cache.db"),
                store_fakeip = context.SimpleDnsItem.FakeIP == true
            };
        }
    }
}
