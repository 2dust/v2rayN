namespace ServiceLib.Tests.Helper;

public class SrsFileHelperTests
{
    [Test]
    [Arguments(null)]
    [Arguments("")]
    [Arguments("   ")]
    [Arguments(".")]
    [Arguments("..")]
    [Arguments("/../../escaped")]
    [Arguments("..\\..\\escaped")]
    [Arguments("../escaped")]
    [Arguments("nested/name")]
    [Arguments("nested\\name")]
    [Arguments("C:evil")]
    [Arguments("cn.")]
    [Arguments("cn ")]
    public async Task IsSafeRuleSetSegment_UnsafeValue_ReturnsFalse(string? value)
    {
        await SrsFileHelper.IsSafeRuleSetSegment(value).Should().BeFalse();
    }

    [Test]
    [Arguments("geoip")]
    [Arguments("geosite")]
    [Arguments("cn")]
    [Arguments("private")]
    [Arguments("google")]
    [Arguments("geolocation-!cn")]
    [Arguments("category-ads-all")]
    [Arguments("google@cn")]
    public async Task IsSafeRuleSetSegment_SafeValue_ReturnsTrue(string value)
    {
        await SrsFileHelper.IsSafeRuleSetSegment(value).Should().BeTrue();
    }

    [Test]
    [Arguments("../evil", "cn")]
    [Arguments("geosite ", "cn")]
    [Arguments("geosite", "/../../escaped")]
    [Arguments("geoip", "..\\..\\escaped")]
    [Arguments("geosite", "nested/name")]
    [Arguments("geosite", "cn.")]
    public async Task TryGetManagedSrsPath_TypeAndName_UnsafeInput_ReturnsFalse(string type, string srsName)
    {
        var srsDir = Path.Combine(Path.GetTempPath(), "v2rayn-srs-helper-test");

        var ok = SrsFileHelper.TryGetManagedSrsPath(srsDir, type, srsName, out var targetPath);

        await ok.Should().BeFalse();
        await targetPath.Should().BeEqualTo(string.Empty);
    }

    [Test]
    [Arguments("")]
    [Arguments("   ")]
    public async Task TryGetManagedSrsPath_EmptyDirectory_ReturnsFalse(string srsDir)
    {
        var ok = SrsFileHelper.TryGetManagedSrsPath(srsDir, "geosite", "cn", out var targetPath);

        await ok.Should().BeFalse();
        await targetPath.Should().BeEqualTo(string.Empty);
    }

    [Test]
    [Arguments("geoip", "cn")]
    [Arguments("geosite", "geolocation-!cn")]
    [Arguments("geosite", "google@cn")]
    public async Task TryGetManagedSrsPath_TypeAndName_SafeInput_ReturnsPathInsideDirectory(string type, string srsName)
    {
        var srsDir = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "v2rayn-srs-helper-test"));

        var ok = SrsFileHelper.TryGetManagedSrsPath(srsDir, type, srsName, out var targetPath);

        await ok.Should().BeTrue();
        await Path.GetFileName(targetPath).Should().BeEqualTo($"{type}-{srsName}.srs");
        var actualDir = Path.GetDirectoryName(targetPath);
        await string.Equals(
            actualDir,
            Path.TrimEndingDirectorySeparator(srsDir),
            OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal).Should().BeTrue();
    }

    [Test]
    [Arguments("geosite-/../../escaped")]
    [Arguments("../outside")]
    [Arguments("nested\\name")]
    [Arguments("geosite-cn.")]
    [Arguments("")]
    public async Task TryGetManagedSrsPath_CombinedRuleSetName_UnsafeInput_ReturnsFalse(string ruleSetName)
    {
        var srsDir = Path.Combine(Path.GetTempPath(), "v2rayn-srs-helper-test");

        var ok = SrsFileHelper.TryGetManagedSrsPath(srsDir, ruleSetName, out var targetPath);

        await ok.Should().BeFalse();
        await targetPath.Should().BeEqualTo(string.Empty);
    }

    [Test]
    [Arguments("geosite-cn")]
    [Arguments("geoip-private")]
    [Arguments("geosite-geolocation-!cn")]
    public async Task TryGetManagedSrsPath_CombinedRuleSetName_SafeInput_ReturnsPathInsideDirectory(string ruleSetName)
    {
        var srsDir = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "v2rayn-srs-helper-test"));

        var ok = SrsFileHelper.TryGetManagedSrsPath(srsDir, ruleSetName, out var targetPath);

        await ok.Should().BeTrue();
        await Path.GetFileName(targetPath).Should().BeEqualTo($"{ruleSetName}.srs");
        var actualDir = Path.GetDirectoryName(targetPath);
        await string.Equals(
            actualDir,
            Path.TrimEndingDirectorySeparator(srsDir),
            OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal).Should().BeTrue();
    }

    [Test]
    [Arguments("../evil", "cn")]
    [Arguments("geosite", "/../../escaped")]
    [Arguments("geoip", "..\\..\\escaped")]
    [Arguments("geosite", "cn ")]
    public async Task GetManagedSrsPath_UnsafeInput_ThrowsInvalidDataException(string type, string srsName)
    {
        var srsDir = Path.Combine(Path.GetTempPath(), "v2rayn-srs-helper-test");

        var threw = false;
        try
        {
            _ = SrsFileHelper.GetManagedSrsPath(srsDir, type, srsName);
        }
        catch (InvalidDataException)
        {
            threw = true;
        }

        await threw.Should().BeTrue();
    }

    [Test]
    public async Task GetManagedSrsPath_SafeInput_ReturnsExpectedFullPath()
    {
        var srsDir = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "v2rayn-srs-helper-test"));

        var path = SrsFileHelper.GetManagedSrsPath(srsDir, "geosite", "category-ads-all");

        await path.Should().BeEqualTo(Path.Combine(Path.TrimEndingDirectorySeparator(srsDir), "geosite-category-ads-all.srs"));
    }
}
