using v2rayN.WebAPI.Services;

namespace v2rayN.WebAPI.Tests;

[NotInParallel]
public class CustomProfilePathContainmentTests
{
    [Test]
    [Arguments("../WebAPIData/WebAPI-auth.json")]
    [Arguments(@"..\WebAPIData\WebAPI-auth.json")]
    [Arguments("/etc/passwd")]
    [Arguments(@"C:\Windows\win.ini")]
    [Arguments("WebAPI-auth.json")]
    [Arguments("webapi-auth.json")]
    [Arguments("guiNConfig.json")]
    [Arguments("guiNDB.db")]
    [Arguments("nested/config.json")]
    [Arguments("")]
    public async Task UnsafeOrReservedCustomProfileAddressIsRejected(string address)
    {
        var valid = V2rayRuntime.TryValidateManagedCustomProfileAddress(address, out var managedPath);
        await valid.Should().BeFalse();
        await managedPath.Should().BeEqualTo(string.Empty);
    }

    [Test]
    public async Task ManagedCustomProfileFileNameInsideGuiConfigsIsAccepted()
    {
        var valid = V2rayRuntime.TryValidateManagedCustomProfileAddress("custom-abcd1234.json", out var managedPath);
        await valid.Should().BeTrue();
        await Path.GetFileName(managedPath).Should().BeEqualTo("custom-abcd1234.json");
    }

    [Test]
    public async Task SaveProfileAsyncRejectsCustomProfilePointingOutsideGuiConfigs()
    {
        var config = SniffingSettingsIntegrationTests.CreateConfig();
        config.SubIndexId = string.Empty;
        SniffingSettingsIntegrationTests.BindAppManagerConfig(config);
        var runtime = new V2rayRuntime(null!, null!, null!, null!, null!);
        var profile = new ProfileItem
        {
            ConfigType = EConfigType.Custom,
            Remarks = "escaped-custom",
            Address = "../WebAPIData/WebAPI-auth.json",
        };

        var result = await runtime.SaveProfileAsync(profile);

        await result.Success.Should().BeFalse();
        await result.Code.Should().BeEqualTo("profile_validation_failed");
    }
}
