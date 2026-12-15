namespace ServiceLib.Tests.Handler;

[NotInParallel]
public class ConfigDbHandlerMigrationTests
{
    [Test]
    public async Task MigrateProfileExtraGroupV2ToV3_ShouldStoreActualConfigTypeName()
    {
        TestDatabase.Initialize();
#pragma warning disable CS0618
        SQLiteHelper.Instance.CreateTable<ProfileGroupItem>();
#pragma warning restore CS0618

        var prefix = Guid.NewGuid().ToString("N");
        var policyGroup = new ProfileItem
        {
            IndexId = $"{prefix}-pg",
            ConfigType = EConfigType.PolicyGroup,
            ConfigVersion = 2,
            Remarks = "legacy-policy-group",
        };
        var proxyChain = new ProfileItem
        {
            IndexId = $"{prefix}-pc",
            ConfigType = EConfigType.ProxyChain,
            ConfigVersion = 2,
            Remarks = "legacy-proxy-chain",
        };

        await SQLiteHelper.Instance.InsertAllAsync([policyGroup, proxyChain]);
        try
        {
            var migrateMethod = typeof(ConfigDbHandler).GetMethod(
                "MigrateProfileExtraGroupV2ToV3",
                BindingFlags.Static | BindingFlags.NonPublic)!;
            var ok = await (Task<bool>)migrateMethod.Invoke(null, null)!;
            await ok.Should().BeTrue();

            var migratedPolicy = await ConfigDbQuery.GetProfileItem(policyGroup.IndexId);
            var migratedChain = await ConfigDbQuery.GetProfileItem(proxyChain.IndexId);

            await migratedPolicy.Should().NotBeNull();
            await migratedPolicy!.ConfigVersion.Should().BeEqualTo(3);
            await migratedPolicy.GetProtocolExtra().GroupType.Should().BeEqualTo(nameof(EConfigType.PolicyGroup));

            await migratedChain.Should().NotBeNull();
            await migratedChain!.ConfigVersion.Should().BeEqualTo(3);
            await migratedChain.GetProtocolExtra().GroupType.Should().BeEqualTo(nameof(EConfigType.ProxyChain));
        }
        finally
        {
            await SQLiteHelper.Instance.DeleteAsync(policyGroup);
            await SQLiteHelper.Instance.DeleteAsync(proxyChain);
        }
    }
}
