using ServiceLib.Tests.CoreConfig;

namespace ServiceLib.Tests.Handler;

[NotInParallel]
public class ConfigDbHandlerDedupTests
{
    [Test]
    [Arguments(false, "1-older", "2-newer")]
    [Arguments(true, "2-newer", "1-older")]
    [Arguments(false, "2-newer", "2-newer")]
    [Arguments(false, "0-other", "0-other")]
    public async Task DedupServerList_ShouldKeepTheActiveServerSelected(bool keepOlder, string active, string expected)
    {
        TestDatabase.Initialize();
        var config = CoreConfigTestFactory.CreateConfig();
        config.GuiItem.KeepOlderDedupl = keepOlder;
        CoreConfigTestFactory.BindAppManagerConfig(config);

        var prefix = Guid.NewGuid().ToString("N");
        var subId = $"{prefix}-sub";
        await SQLiteHelper.Instance.InsertAllAsync([
            CreateProfile($"{prefix}-0-other", subId, "10.0.0.9"),
            CreateProfile($"{prefix}-1-older", subId, "10.0.0.1"),
            CreateProfile($"{prefix}-2-newer", subId, "10.0.0.1"),
        ]);
        config.IndexId = $"{prefix}-{active}";
        try
        {
            var result = await ConfigDbHandler.DedupServerList(subId);

            await result.Item1.Should().BeEqualTo(3);
            await result.Item2.Should().BeEqualTo(2);
            await config.IndexId.Should().BeEqualTo($"{prefix}-{expected}");
            await (await ConfigDbQuery.GetProfileItem(config.IndexId)).Should().NotBeNull();
        }
        finally
        {
            await ConfigDbHandler.RemoveServersViaSubid(subId, false);
        }
    }

    private static ProfileItem CreateProfile(string indexId, string subId, string address) => new()
    {
        IndexId = indexId,
        ConfigType = EConfigType.Trojan,
        CoreType = ECoreType.Xray,
        Remarks = indexId,
        Address = address,
        Port = 443,
        Password = "secret",
        Network = nameof(ETransport.raw),
        StreamSecurity = string.Empty,
        Subid = subId,
    };
}
