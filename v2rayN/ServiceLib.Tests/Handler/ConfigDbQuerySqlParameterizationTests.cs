namespace ServiceLib.Tests.Handler;

[NotInParallel]
public class ConfigDbQuerySqlParameterizationTests
{
    [Test]
    public async Task ProfileModels_SubidWithSqlPayload_ShouldNotLeakOtherSubscriptionsOrThrow()
    {
        TestDatabase.Initialize();
        var prefix = Guid.NewGuid().ToString("N");
        var subA = new SubItem { Id = $"{prefix}-sub-a", Remarks = "Sub A", Url = "https://example.test/a" };
        var subB = new SubItem { Id = $"{prefix}-sub-b", Remarks = "Sub B", Url = "https://example.test/b" };
        var profileA = CreateProfile($"{prefix}-p-a", subA.Id, "Node A", "a.example.test", isSub: true);
        var profileB = CreateProfile($"{prefix}-p-b", subB.Id, "Node B", "b.example.test", isSub: false);

        await SQLiteHelper.Instance.InsertAllAsync([subA, subB]);
        await SQLiteHelper.Instance.InsertAllAsync([profileA, profileB]);
        try
        {
            var injected = await ConfigDbQuery.ProfileModels($"{prefix}-none' OR '1'='1", string.Empty);
            await (injected?.Count ?? 0).Should().BeEqualTo(0);

            var danglingQuote = await ConfigDbQuery.ProfileModels($"{prefix}-none'", string.Empty);
            await (danglingQuote?.Count ?? 0).Should().BeEqualTo(0);

            var exact = await ConfigDbQuery.ProfileModels(subA.Id, string.Empty);
            await exact.Should().NotBeNull();
            await exact!.Count.Should().BeEqualTo(1);
            await exact[0].IndexId.Should().BeEqualTo(profileA.IndexId);
        }
        finally
        {
            await SQLiteHelper.Instance.DeleteAsync(profileA);
            await SQLiteHelper.Instance.DeleteAsync(profileB);
            await SQLiteHelper.Instance.DeleteAsync(subA);
            await SQLiteHelper.Instance.DeleteAsync(subB);
        }
    }

    [Test]
    public async Task ProfileModels_FilterWithApostrophe_ShouldMatchLiteralTextSafely()
    {
        TestDatabase.Initialize();
        var prefix = Guid.NewGuid().ToString("N");
        var sub = new SubItem { Id = $"{prefix}-sub", Remarks = "Sub", Url = "https://example.test/sub" };
        var apostropheProfile = CreateProfile($"{prefix}-p1", sub.Id, $"John's {prefix}", "node1.example.test", isSub: false);
        var otherProfile = CreateProfile($"{prefix}-p2", sub.Id, $"Other {prefix}", "node2.example.test", isSub: false);

        await SQLiteHelper.Instance.InsertAsync(sub);
        await SQLiteHelper.Instance.InsertAllAsync([apostropheProfile, otherProfile]);
        try
        {
            var matched = await ConfigDbQuery.ProfileModels(sub.Id, $"John's {prefix}");
            await matched.Should().NotBeNull();
            await matched!.Count.Should().BeEqualTo(1);
            await matched[0].IndexId.Should().BeEqualTo(apostropheProfile.IndexId);

            var injectedFilter = await ConfigDbQuery.ProfileModels(sub.Id, "nonexistent') OR 1=1 --");
            await (injectedFilter?.Count ?? 0).Should().BeEqualTo(0);
        }
        finally
        {
            await SQLiteHelper.Instance.DeleteAsync(apostropheProfile);
            await SQLiteHelper.Instance.DeleteAsync(otherProfile);
            await SQLiteHelper.Instance.DeleteAsync(sub);
        }
    }

    [Test]
    public async Task RemoveServersViaSubid_SubidWithSqlPayload_ShouldNotDeleteOtherSubscriptions()
    {
        TestDatabase.Initialize();
        var prefix = Guid.NewGuid().ToString("N");
        var subA = $"{prefix}-sub-a";
        var subB = $"{prefix}-sub-b";
        var profileA = CreateProfile($"{prefix}-p-a", subA, "Node A", "a.example.test", isSub: true);
        var profileB = CreateProfile($"{prefix}-p-b", subB, "Node B", "b.example.test", isSub: false);

        await SQLiteHelper.Instance.InsertAllAsync([profileA, profileB]);
        try
        {
            await ConfigDbHandler.RemoveServersViaSubid($"{prefix}-none' OR '1'='1", isSub: true);
            await (await ConfigDbQuery.GetProfileItem(profileA.IndexId)).Should().NotBeNull();
            await (await ConfigDbQuery.GetProfileItem(profileB.IndexId)).Should().NotBeNull();

            await ConfigDbHandler.RemoveServersViaSubid($"{prefix}-none' OR '1'='1", isSub: false);
            await (await ConfigDbQuery.GetProfileItem(profileA.IndexId)).Should().NotBeNull();
            await (await ConfigDbQuery.GetProfileItem(profileB.IndexId)).Should().NotBeNull();

            await ConfigDbHandler.RemoveServersViaSubid(subA, isSub: true);
            await (await ConfigDbQuery.GetProfileItem(profileA.IndexId)).Should().BeNull();
            await (await ConfigDbQuery.GetProfileItem(profileB.IndexId)).Should().NotBeNull();
        }
        finally
        {
            await SQLiteHelper.Instance.DeleteAsync(profileA);
            await SQLiteHelper.Instance.DeleteAsync(profileB);
        }
    }

    private static ProfileItem CreateProfile(string indexId, string subid, string remarks, string address, bool isSub)
    {
        return new ProfileItem
        {
            IndexId = indexId,
            ConfigType = EConfigType.VLESS,
            Remarks = remarks,
            Address = address,
            Port = 443,
            Subid = subid,
            IsSub = isSub,
        };
    }
}
