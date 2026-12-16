namespace ServiceLib.Tests.Common;

[NotInParallel]
public class FileUtilsTests
{
    [Test]
    [Arguments("../outside.json")]
    [Arguments(@"..\outside.json")]
    [Arguments("nested/file.json")]
    [Arguments(@"nested\file.json")]
    [Arguments("/etc/passwd")]
    [Arguments(@"C:\Windows\win.ini")]
    [Arguments(".")]
    [Arguments("..")]
    [Arguments("")]
    [Arguments("   ")]
    [Arguments("bad.")]
    [Arguments("bad ")]
    [Arguments("guiNConfig.json")]
    [Arguments("GUINCONFIG.JSON")]
    [Arguments("guiNDB.db")]
    public async Task DeleteConfigFile_UnsafeOrReservedNames_ShouldReturnFalse(string unsafeName)
    {
        TestDatabase.Initialize();
        await FileUtils.DeleteConfigFile(unsafeName).Should().BeFalse();
        await File.Exists(Utils.GetConfigPath("guiNDB.db")).Should().BeTrue();
    }

    [Test]
    public async Task DeleteConfigFile_ManagedFile_ShouldDeleteOnlyInsideGuiConfigs()
    {
        var managedName = $"delete-test-{Guid.NewGuid():N}.json";
        var managedPath = Utils.GetConfigPath(managedName);
        var outsideFile = Path.Combine(Path.GetTempPath(), $"v2rayn-outside-keep-{Guid.NewGuid():N}.txt");
        await File.WriteAllTextAsync(managedPath, "{}");
        await File.WriteAllTextAsync(outsideFile, "keep");
        try
        {
            await FileUtils.DeleteConfigFile(outsideFile).Should().BeFalse();
            await File.Exists(outsideFile).Should().BeTrue();

            await FileUtils.DeleteConfigFile(managedName).Should().BeTrue();
            await File.Exists(managedPath).Should().BeFalse();
            await FileUtils.DeleteConfigFile(managedName).Should().BeFalse();
        }
        finally
        {
            if (File.Exists(managedPath))
            {
                File.Delete(managedPath);
            }
            if (File.Exists(outsideFile))
            {
                File.Delete(outsideFile);
            }
        }
    }

    [Test]
    public async Task RemoveProfileItem_And_RemoveServersViaSubid_ShouldIgnoreOutsidePathAndDeleteManagedOutbound()
    {
        TestDatabase.Initialize();
        var managedFileName = $"outbound-test-{Guid.NewGuid():N}.json";
        var managedPath = Utils.GetConfigPath(managedFileName);
        var outsideFile = Path.Combine(Path.GetTempPath(), $"v2rayn-outside-sub-{Guid.NewGuid():N}.json");
        await File.WriteAllTextAsync(managedPath, "{\"protocol\":\"freedom\"}");
        await File.WriteAllTextAsync(outsideFile, "{\"secret\":true}");

        var subId = $"sub-delete-test-{Guid.NewGuid():N}";
        var managedOutbound = new ProfileItem
        {
            IndexId = $"p-outbound-managed-{Guid.NewGuid():N}",
            ConfigType = EConfigType.Outbound,
            Remarks = "managed-outbound",
            Address = managedFileName,
        };
        var outsideOutbound = new ProfileItem
        {
            IndexId = $"p-outbound-outside-{Guid.NewGuid():N}",
            ConfigType = EConfigType.Outbound,
            Remarks = "outside-outbound",
            Address = outsideFile,
        };
        var outsideCustom = new ProfileItem
        {
            IndexId = $"p-custom-outside-{Guid.NewGuid():N}",
            ConfigType = EConfigType.Custom,
            Remarks = "outside-custom",
            Address = outsideFile,
            Subid = subId,
        };

        await SQLiteHelper.Instance.InsertAllAsync([managedOutbound, outsideOutbound, outsideCustom]);
        try
        {
            var removeMethod = typeof(ConfigDbHandler).GetMethod("RemoveProfileItem", BindingFlags.Static | BindingFlags.NonPublic)!;
            await (Task<int>)removeMethod.Invoke(null, [managedOutbound.IndexId])!;
            await (Task<int>)removeMethod.Invoke(null, [outsideOutbound.IndexId])!;
            await ConfigDbHandler.RemoveServersViaSubid(subId, isSub: false);

            await File.Exists(managedPath).Should().BeFalse();
            await File.Exists(outsideFile).Should().BeTrue();
            await (await ConfigDbQuery.GetProfileItem(outsideCustom.IndexId)).Should().BeNull();
        }
        finally
        {
            await SQLiteHelper.Instance.DeleteAsync(managedOutbound);
            await SQLiteHelper.Instance.DeleteAsync(outsideOutbound);
            await SQLiteHelper.Instance.DeleteAsync(outsideCustom);
            if (File.Exists(managedPath))
            {
                File.Delete(managedPath);
            }
            if (File.Exists(outsideFile))
            {
                File.Delete(outsideFile);
            }
        }
    }
}
