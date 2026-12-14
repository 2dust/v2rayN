namespace ServiceLib.Tests.Handler;

[NotInParallel]
public class SubItemTypeTests
{
    [Test]
    public async Task MigrationFillsOnlyUnspecifiedTypesAndIsRepeatable()
    {
        TestDatabase.Initialize();
        var database = SQLiteHelper.Instance;
        var prefix = Guid.NewGuid().ToString("N");
        var items = new[]
        {
            new SubItem { Id = prefix + "-empty", Remarks = "empty", Url = " \t" },
            new SubItem { Id = prefix + "-url", Remarks = "url", Url = "https://example.test/sub" },
            new SubItem { Id = prefix + "-group", Remarks = "group", Url = "https://example.test/retained", SubItemType = ESubItemType.Group },
            new SubItem { Id = prefix + "-subscription", Remarks = "subscription", Url = "", SubItemType = ESubItemType.Subscription },
        };
        try
        {
            await database.InsertAllAsync(items);
            await database.ExecuteAsync($"UPDATE SubItem SET SubItemType = NULL WHERE Id = '{items[0].Id}'");
            await ConfigDbHandler.MigrateSubItemTypes();
            await ConfigDbHandler.MigrateSubItemTypes();

            var empty = await ConfigDbQuery.GetSubItem(items[0].Id);
            var url = await ConfigDbQuery.GetSubItem(items[1].Id);
            var group = await ConfigDbQuery.GetSubItem(items[2].Id);
            var subscription = await ConfigDbQuery.GetSubItem(items[3].Id);
            await empty!.SubItemType.Should().BeEqualTo(ESubItemType.Group);
            await url!.SubItemType.Should().BeEqualTo(ESubItemType.Subscription);
            await group!.SubItemType.Should().BeEqualTo(ESubItemType.Group);
            await group.IsSubscription().Should().BeFalse();
            await subscription!.SubItemType.Should().BeEqualTo(ESubItemType.Subscription);
            await subscription.IsSubscription().Should().BeFalse();
        }
        finally
        {
            foreach (var item in items)
            {
                await database.DeleteAsync(item);
            }
        }
    }

    [Test]
    public async Task IsSubscriptionRequiresSubscriptionTypeAndNonEmptyUrl()
    {
        var item = new SubItem { SubItemType = ESubItemType.Group, Url = "https://example.test/sub" };
        await item.IsSubscription().Should().BeFalse();

        item.SubItemType = ESubItemType.Subscription;
        await item.IsSubscription().Should().BeTrue();
        item.Url = "";
        await item.IsSubscription().Should().BeFalse();
        item.Url = " \t ";
        await item.IsSubscription().Should().BeFalse();
        item.Url = null!;
        await item.IsSubscription().Should().BeFalse();
    }

    [Test]
    public async Task SubscriptionAutoUpdateRequiresSubscriptionUrlAndPositiveInterval()
    {
        var item = new SubItem { SubItemType = ESubItemType.Group, Url = "https://example.test/sub", AutoUpdateInterval = 10 };
        await item.IsSubscriptionAutoUpdate().Should().BeFalse();
        item.SubItemType = ESubItemType.Subscription;
        await item.IsSubscriptionAutoUpdate().Should().BeTrue();
        item.Url = " \t ";
        await item.IsSubscriptionAutoUpdate().Should().BeFalse();
        item.Url = "https://example.test/sub";
        item.AutoUpdateInterval = 0;
        await item.IsSubscriptionAutoUpdate().Should().BeFalse();
        item.AutoUpdateInterval = -1;
        await item.IsSubscriptionAutoUpdate().Should().BeFalse();
    }

    [Test]
    public async Task SubscriptionUpdateChecksTypeIdAndUrl()
    {
        var handler = new SubscriptionHandler(new Config(), false, (_, _) => Task.CompletedTask);
        var validate = typeof(SubscriptionHandler).GetMethod(
            "IsValidSubscription", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var item = new SubItem
        {
            Id = "group",
            Url = "https://example.test/sub",
            SubItemType = ESubItemType.Group,
        };

        bool IsValid() => (bool)validate.Invoke(handler, [item])!;

        await IsValid().Should().BeFalse();

        item.SubItemType = ESubItemType.Subscription;
        await IsValid().Should().BeTrue();

        item.Id = "";
        await IsValid().Should().BeFalse();
        item.Id = " \t ";
        await IsValid().Should().BeFalse();

        item.Id = "group";
        item.Url = "";
        await IsValid().Should().BeFalse();
        item.Url = "ftp://example.test/sub";
        await IsValid().Should().BeFalse();
        item.Url = "http://example.test/sub";
        await IsValid().Should().BeTrue();
    }

    [Test]
    public async Task ChangingTypePersistsWithoutRemovingProfilesOrUrl()
    {
        TestDatabase.Initialize();
        var database = SQLiteHelper.Instance;
        var item = new SubItem
        {
            Id = Guid.NewGuid().ToString("N"),
            Remarks = "subscription",
            Url = "https://example.test/sub",
            SubItemType = ESubItemType.Subscription,
        };
        var profile = new ProfileItem { IndexId = Guid.NewGuid().ToString("N"), Subid = item.Id, IsSub = true };
        try
        {
            await database.InsertAsync(item);
            await database.InsertAsync(profile);
            item.SubItemType = ESubItemType.Group;
            await (await ConfigDbHandler.AddSubItem(item)).Should().BeEqualTo(0);
            var group = await ConfigDbQuery.GetSubItem(item.Id);
            await group!.SubItemType.Should().BeEqualTo(ESubItemType.Group);
            await group.Url.Should().BeEqualTo(item.Url);
            await (await ConfigDbQuery.GetProfileItem(profile.IndexId))!.Subid.Should().BeEqualTo(item.Id);

            group.SubItemType = ESubItemType.Subscription;
            await (await ConfigDbHandler.AddSubItem(group)).Should().BeEqualTo(0);
            await (await ConfigDbQuery.GetSubItem(item.Id))!.SubItemType.Should().BeEqualTo(ESubItemType.Subscription);
            await (await ConfigDbQuery.GetProfileItem(profile.IndexId))!.Subid.Should().BeEqualTo(item.Id);
        }
        finally
        {
            await database.DeleteAsync(profile);
            await database.DeleteAsync(item);
        }
    }
}
