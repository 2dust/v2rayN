namespace ServiceLib.Tests.Common;

public class SecurityGeositeTests
{
    [Test]
    public async Task TryParseSecurityGeositeCategory_AcceptsExtSecurityDat()
    {
        await Global.TryParseSecurityGeositeCategory("ext:security.dat:malware", out var category).Should().BeTrue();
        await category.Should().BeEqualTo("malware");
        await Global.TryParseSecurityGeositeCategory("ext:security.dat:phishing", out category).Should().BeTrue();
        await category.Should().BeEqualTo("phishing");
        await Global.TryParseSecurityGeositeCategory("ext:security.dat:cryptominers", out category).Should().BeTrue();
        await category.Should().BeEqualTo("cryptominers");
    }

    [Test]
    public async Task TryParseSecurityGeositeCategory_AcceptsGeositeAndRejectsOthers()
    {
        await Global.TryParseSecurityGeositeCategory("geosite:malware", out var category).Should().BeTrue();
        await category.Should().BeEqualTo("malware");
        await Global.TryParseSecurityGeositeCategory("geosite:google", out _).Should().BeFalse();
        await Global.TryParseSecurityGeositeCategory("ext:other.dat:malware", out _).Should().BeFalse();
        await Global.TryParseSecurityGeositeCategory("ext:security.dat:google", out _).Should().BeFalse();
        await Global.TryParseSecurityGeositeCategory(null, out _).Should().BeFalse();
        await Global.TryParseSecurityGeositeCategory("domain:example.com", out _).Should().BeFalse();
    }

    [Test]
    public async Task BuildRussiaSecureRoutingItems_ReturnsThreeSecureProfilesWithExtBlockRule()
    {
        var items = ConfigDbHandler.BuildRussiaSecureRoutingItems(0, []);

        await items.Count.Should().BeEqualTo(3);
        await items.Select(item => item.Remarks).SequenceEqual(Global.RussiaSecureRoutingProfiles.Select(profile => profile.Remarks)).Should().BeTrue();
        foreach (var item in items)
        {
            var rules = JsonUtils.Deserialize<List<RulesItem>>(item.RuleSet);
            await (rules is not null && rules.Count > 0).Should().BeTrue();
            var first = rules![0];
            await first.OutboundTag.Should().BeEqualTo("block");
            await first.Domain!.SequenceEqual(new[]
            {
                "ext:security.dat:malware",
                "ext:security.dat:phishing",
                "ext:security.dat:cryptominers",
            }).Should().BeTrue();
        }
    }

    [Test]
    public async Task BuildRussiaSecureRoutingItems_SkipsAlreadyPresentProfiles()
    {
        var existing = new List<RoutingItem>
        {
            new() { Remarks = "ru-всё-защищенный" },
        };

        var items = ConfigDbHandler.BuildRussiaSecureRoutingItems(10, existing);

        await items.Count.Should().BeEqualTo(2);
        await items.All(item => item.Remarks != "ru-всё-защищенный").Should().BeTrue();
        await items.All(item => item.Sort > 10).Should().BeTrue();
    }
}
