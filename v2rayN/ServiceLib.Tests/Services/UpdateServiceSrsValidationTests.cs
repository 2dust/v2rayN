namespace ServiceLib.Tests.Services;

public class UpdateServiceSrsValidationTests
{
    [Test]
    [Arguments("geosite", "/../../escaped")]
    [Arguments("geoip", "..\\..\\escaped")]
    [Arguments("geosite", "../escaped")]
    [Arguments("geosite", "nested/name")]
    [Arguments("geosite", "nested\\name")]
    [Arguments("geosite", "C:evil")]
    [Arguments("geosite", ".")]
    [Arguments("geosite", "..")]
    [Arguments("geosite", "")]
    [Arguments("geosite", "   ")]
    [Arguments("geosite", "cn.")]
    [Arguments("geosite", "cn ")]
    public async Task GetSrsFileRequest_UnsafeRuleSetName_ReturnsNull(string type, string srsName)
    {
        var service = await CreateUpdateServiceAsync();

        var request = InvokeGetSrsFileRequest(service, type, srsName);

        await request.Should().BeNull();
    }

    [Test]
    [Arguments("geoip", "cn")]
    [Arguments("geoip", "private")]
    [Arguments("geosite", "google")]
    [Arguments("geosite", "geolocation-!cn")]
    [Arguments("geosite", "category-ads-all")]
    [Arguments("geosite", "google@cn")]
    public async Task GetSrsFileRequest_SafeRuleSetName_ReturnsManagedPathInsideSrssDirectory(string type, string srsName)
    {
        var service = await CreateUpdateServiceAsync();
        var srsDir = Path.GetFullPath(Utils.GetBinPath("srss"))
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

        var request = InvokeGetSrsFileRequest(service, type, srsName);

        await request.Should().NotBeNull();
        await request!.DisplayFileName.Should().BeEqualTo($"{type}-{srsName}.srs");
        var actualDir = Path.GetDirectoryName(Path.GetFullPath(request.FilePath));
        await string.Equals(
            actualDir,
            srsDir,
            OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal).Should().BeTrue();
    }

    [Test]
    public async Task AddPrefixedItems_NullEntryInList_IsIgnoredSafely()
    {
        var service = await CreateUpdateServiceAsync();
        var method = typeof(UpdateService).GetMethod("AddPrefixedItems", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var output = new List<string>();

        method.Invoke(service, [new List<string> { null!, "geosite:cn", "domain:example.com" }, Global.GeoSitePrefix, output]);

        await output.SequenceEqual(["cn"]).Should().BeTrue();
    }

    private static async Task<UpdateService> CreateUpdateServiceAsync()
    {
        var config = new Config
        {
            GuiItem = new GUIItem(),
            RoutingBasicItem = new RoutingBasicItem(),
        };
        await CertPemManager.Instance.Init(config);
        return new UpdateService(new DownloadService(), config, (_, _) => Task.CompletedTask);
    }

    private static FileDownloadRequest? InvokeGetSrsFileRequest(UpdateService service, string type, string srsName)
    {
        var method = typeof(UpdateService).GetMethod("GetSrsFileRequest", BindingFlags.Instance | BindingFlags.NonPublic)!;
        return (FileDownloadRequest?)method.Invoke(service, [type, srsName]);
    }
}
