namespace ServiceLib.Tests.Handler;

[NotInParallel]
public class ConfigDbHandlerCustomPathTests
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
    public async Task TryGetManagedConfigFilePath_UnsafePaths_ShouldReturnFalse(string unsafeAddress)
    {
        var ok = ConfigDbHandler.TryGetManagedConfigFilePath(unsafeAddress, out var fullPath);
        await ok.Should().BeFalse();
        await fullPath.Should().BeEqualTo(string.Empty);
    }

    [Test]
    public async Task TryGetManagedConfigFilePath_SafeFileName_ShouldResolveInsideGuiConfigs()
    {
        var ok = ConfigDbHandler.TryGetManagedConfigFilePath("custom-1234.json", out var fullPath);
        await ok.Should().BeTrue();
        await Path.GetFileName(fullPath).Should().BeEqualTo("custom-1234.json");
        await Path.GetDirectoryName(fullPath)!.Should().BeEqualTo(Path.TrimEndingDirectorySeparator(Path.GetFullPath(Utils.GetConfigPath())));
    }

    [Test]
    public async Task RemoveServersViaSubid_TraversalAddress_ShouldNotDeleteFileOutsideGuiConfigs()
    {
        TestDatabase.Initialize();
        var outsideFile = Path.Combine(Path.GetTempPath(), $"v2rayn-outside-keep-{Guid.NewGuid():N}.txt");
        await File.WriteAllTextAsync(outsideFile, "keep-me");
        var subId = $"sub-path-test-{Guid.NewGuid():N}";
        var profile = new ProfileItem
        {
            IndexId = $"p-traversal-{Guid.NewGuid():N}",
            ConfigType = EConfigType.Custom,
            Remarks = "traversal-custom",
            Address = outsideFile,
            Subid = subId,
        };

        await SQLiteHelper.Instance.InsertAsync(profile);
        try
        {
            await ConfigDbHandler.RemoveServersViaSubid(subId, isSub: false);

            await File.Exists(outsideFile).Should().BeTrue();
            await (await ConfigDbQuery.GetProfileItem(profile.IndexId)).Should().BeNull();
        }
        finally
        {
            await SQLiteHelper.Instance.DeleteAsync(profile);
            if (File.Exists(outsideFile))
            {
                File.Delete(outsideFile);
            }
        }
    }

    [Test]
    public async Task RemoveProfileItem_OutboundProfile_ShouldDeleteManagedFileAndIgnoreOutsidePath()
    {
        TestDatabase.Initialize();
        var managedFileName = $"outbound-test-{Guid.NewGuid():N}.json";
        var managedPath = Utils.GetConfigPath(managedFileName);
        await File.WriteAllTextAsync(managedPath, "{\"protocol\":\"freedom\"}");

        var outsideFile = Path.Combine(Path.GetTempPath(), $"v2rayn-outside-outbound-{Guid.NewGuid():N}.json");
        await File.WriteAllTextAsync(outsideFile, "{\"secret\":true}");

        var managedProfile = new ProfileItem
        {
            IndexId = $"p-outbound-managed-{Guid.NewGuid():N}",
            ConfigType = EConfigType.Outbound,
            Remarks = "managed-outbound",
            Address = managedFileName,
        };
        var outsideProfile = new ProfileItem
        {
            IndexId = $"p-outbound-outside-{Guid.NewGuid():N}",
            ConfigType = EConfigType.Outbound,
            Remarks = "outside-outbound",
            Address = outsideFile,
        };

        await SQLiteHelper.Instance.InsertAllAsync([managedProfile, outsideProfile]);
        try
        {
            var removeMethod = typeof(ConfigDbHandler).GetMethod("RemoveProfileItem", BindingFlags.Static | BindingFlags.NonPublic)!;
            await (Task<int>)removeMethod.Invoke(null, [managedProfile.IndexId])!;
            await (Task<int>)removeMethod.Invoke(null, [outsideProfile.IndexId])!;

            await File.Exists(managedPath).Should().BeFalse();
            await File.Exists(outsideFile).Should().BeTrue();
        }
        finally
        {
            await SQLiteHelper.Instance.DeleteAsync(managedProfile);
            await SQLiteHelper.Instance.DeleteAsync(outsideProfile);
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
    public async Task InnerFmt_OutboundWithOutsidePath_ShouldNotReadArbitraryHostFile()
    {
        var outsideJson = Path.Combine(Path.GetTempPath(), $"v2rayn-outside-secret-{Guid.NewGuid():N}.json");
        await File.WriteAllTextAsync(outsideJson, "{\"secret\":\"do-not-export\"}");

        var managedName = $"managed-outbound-{Guid.NewGuid():N}.json";
        var managedJson = Utils.GetConfigPath(managedName);
        await File.WriteAllTextAsync(managedJson, "{\"protocol\":\"freedom\"}");
        try
        {
            var outsideItem = new ProfileItem
            {
                IndexId = "out-1",
                ConfigType = EConfigType.Outbound,
                Remarks = "outside",
                Address = outsideJson,
            };
            var blockedUri = InnerFmt.ToUri([outsideItem]);
            await string.IsNullOrEmpty(blockedUri).Should().BeTrue();

            var managedItem = new ProfileItem
            {
                IndexId = "out-2",
                ConfigType = EConfigType.Outbound,
                Remarks = "managed",
                Address = managedName,
            };
            var allowedUri = InnerFmt.ToUri([managedItem]);
            await string.IsNullOrEmpty(allowedUri).Should().BeFalse();
        }
        finally
        {
            if (File.Exists(outsideJson))
            {
                File.Delete(outsideJson);
            }
            if (File.Exists(managedJson))
            {
                File.Delete(managedJson);
            }
        }
    }
}
