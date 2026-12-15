using Microsoft.Extensions.Configuration;
using ServiceLib.Helper;
using v2rayN.WebAPI.Services;

namespace v2rayN.WebAPI.Tests;

[NotInParallel]
public class DeleteLastProfileTests
{
    [Test]
    public async Task DeleteProfilesAsyncClearsStaleIndexIdWhenDeletingLastRemainingProfile()
    {
        var config = SniffingSettingsIntegrationTests.CreateConfig();
        SniffingSettingsIntegrationTests.BindAppManagerConfig(config);
        SQLiteHelper.Instance.CreateTable<ProfileItem>();
        SQLiteHelper.Instance.CreateTable<SubItem>();

        var existingProfiles = await SQLiteHelper.Instance.TableAsync<ProfileItem>().ToListAsync();
        await SQLiteHelper.Instance.DeleteAllAsync<ProfileItem>();

        var lastProfile = new ProfileItem
        {
            IndexId = $"last-running-{Guid.NewGuid():N}",
            ConfigType = EConfigType.SOCKS,
            Remarks = "last-profile",
            Address = "127.0.0.1",
            Port = 1080,
        };
        await SQLiteHelper.Instance.InsertAsync(lastProfile);
        config.IndexId = lastProfile.IndexId;

        var runtime = new V2rayRuntime(
            new EventHub(),
            new LogBuffer(),
            new ConfigurationBuilder().Build(),
            null!,
            new RuntimeOperationCoordinator());

        try
        {
            var result = await runtime.DeleteProfilesAsync([lastProfile.IndexId]);

            await result.Success.Should().BeTrue();
            await config.IndexId.Should().BeEqualTo(string.Empty);
            await (await ConfigDbQuery.GetProfileItem(lastProfile.IndexId)).Should().BeNull();
        }
        finally
        {
            await SQLiteHelper.Instance.DeleteAllAsync<ProfileItem>();
            if (existingProfiles.Count > 0)
            {
                await SQLiteHelper.Instance.InsertAllAsync(existingProfiles);
            }
        }
    }

    [Test]
    public async Task DeleteSubscriptionAsyncClearsStaleIndexIdWhenDeletingLastRemainingProfile()
    {
        var config = SniffingSettingsIntegrationTests.CreateConfig();
        SniffingSettingsIntegrationTests.BindAppManagerConfig(config);
        SQLiteHelper.Instance.CreateTable<ProfileItem>();
        SQLiteHelper.Instance.CreateTable<SubItem>();

        var existingProfiles = await SQLiteHelper.Instance.TableAsync<ProfileItem>().ToListAsync();
        await SQLiteHelper.Instance.DeleteAllAsync<ProfileItem>();

        var sub = new SubItem
        {
            Id = $"sub-last-{Guid.NewGuid():N}",
            Remarks = "last-sub",
            Url = "https://example.test/sub",
        };
        var lastProfile = new ProfileItem
        {
            IndexId = $"last-sub-profile-{Guid.NewGuid():N}",
            ConfigType = EConfigType.SOCKS,
            Remarks = "last-sub-profile",
            Address = "127.0.0.1",
            Port = 1080,
            Subid = sub.Id,
        };
        await SQLiteHelper.Instance.InsertAsync(sub);
        await SQLiteHelper.Instance.InsertAsync(lastProfile);
        config.IndexId = lastProfile.IndexId;

        var runtime = new V2rayRuntime(
            new EventHub(),
            new LogBuffer(),
            new ConfigurationBuilder().Build(),
            null!,
            new RuntimeOperationCoordinator());

        try
        {
            var result = await runtime.DeleteSubscriptionAsync(sub.Id);

            await result.Success.Should().BeTrue();
            await config.IndexId.Should().BeEqualTo(string.Empty);
        }
        finally
        {
            await SQLiteHelper.Instance.DeleteAsync(sub);
            await SQLiteHelper.Instance.DeleteAllAsync<ProfileItem>();
            if (existingProfiles.Count > 0)
            {
                await SQLiteHelper.Instance.InsertAllAsync(existingProfiles);
            }
        }
    }
}
