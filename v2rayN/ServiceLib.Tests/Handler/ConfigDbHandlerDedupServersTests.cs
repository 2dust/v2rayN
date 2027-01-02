using ServiceLib.Tests.CoreConfig;

namespace ServiceLib.Tests.Handler;

[NotInParallel]
public class ConfigDbHandlerDedupServersTests
{
    [Test]
    [Arguments(EConfigType.Naive, "{}", """{"NaiveQuic":true}""")]
    [Arguments(EConfigType.Hysteria2, "{}", """{"Ports":"20000-30000"}""")]
    [Arguments(EConfigType.Hysteria2, """{"Hy2RealmUrl":"realm://public@example.com:443/one"}""",
        """{"Hy2RealmUrl":"realm://public@example.com:443/two"}""")]
    [Arguments(EConfigType.WireGuard, """{"WgPublicKey":"one"}""", """{"WgPublicKey":"two"}""")]
    [Arguments(EConfigType.MASQUE, """{"MasquePath":"/one"}""", """{"MasquePath":"/two"}""")]
    [Arguments(EConfigType.MASQUE, """{"WarpPrivateKey":"one"}""", """{"WarpPrivateKey":"two"}""")]
    public async Task DedupServerList_DifferentServersOnSameAddress_ShouldKeepBoth(
        EConfigType configType, string firstExtra, string secondExtra)
    {
        await (await DedupAndCount(configType, firstExtra, secondExtra)).Should().BeEqualTo(2);
    }

    [Test]
    [Arguments(EConfigType.Naive, "{}", """{"NaiveQuic":false}""")]
    [Arguments(EConfigType.Hysteria2, """{"Ports":"20000-30000"}""", """{"Ports":"20000-30000","UpMbps":50}""")]
    public async Task DedupServerList_SameServer_ShouldKeepOne(
        EConfigType configType, string firstExtra, string secondExtra)
    {
        await (await DedupAndCount(configType, firstExtra, secondExtra)).Should().BeEqualTo(1);
    }

    private static async Task<int> DedupAndCount(EConfigType configType, params string[] protoExtras)
    {
        CoreConfigTestFactory.BindAppManagerConfig(CoreConfigTestFactory.CreateConfig());
        TestDatabase.Initialize();

        var subId = $"sub-dedup-{Guid.NewGuid():N}";
        await SQLiteHelper.Instance.InsertAllAsync(protoExtras.Select((protoExtra, index) => new ProfileItem
        {
            IndexId = $"{subId}-{index}",
            Subid = subId,
            ConfigType = configType,
            Remarks = $"node {index}",
            Address = "example.com",
            Port = 443,
            Password = "password",
            ProtoExtra = protoExtra,
        }));

        await ConfigDbHandler.DedupServerList(subId);

        return (await ConfigDbQuery.ProfileItems(subId))!.Count;
    }
}
