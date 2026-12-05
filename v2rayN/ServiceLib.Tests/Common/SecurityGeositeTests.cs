namespace ServiceLib.Tests.Common;

public class SecurityGeositeTests
{
    private static RoutingItem SourceItem(string remarks, string domainStrategy = "", params string[] domains) => new()
    {
        Remarks = remarks,
        Url = string.Empty,
        DomainStrategy = domainStrategy,
        RuleSet = JsonUtils.Serialize(new List<RulesItem>
        {
            new() { Remarks = "upstream", OutboundTag = "proxy", Domain = domains.ToList() },
        }, false),
    };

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
    public async Task GetRussiaSecureRemarks_MapsKnownUpstreamProfiles()
    {
        await Global.GetRussiaSecureRemarks("RUv1-Всё").Should().BeEqualTo("ru-всё-защищенный");
        await Global.GetRussiaSecureRemarks("RUv1-Всё, кроме РФ").Should().BeEqualTo("ru-всё, кроме РФ-защищенный");
        await Global.GetRussiaSecureRemarks("RUv1-Заблокированное").Should().BeEqualTo("ru-заблокированные-защищенный");
        await Global.GetRussiaSecureRemarks("R1-Region rules").Should().BeEqualTo("R1-Region rules-защищенный");
    }

    [Test]
    public async Task BuildRussiaSecureRoutingItems_ClonesUpstreamAndPrependsExtBlockRule()
    {
        var sources = new[]
        {
            SourceItem("RUv1-Всё", domains: "geosite:google"),
            SourceItem("RUv1-Всё, кроме РФ", "IPOnDemand", "geosite:ru-available-only-inside"),
            SourceItem("RUv1-Заблокированное", domains: "geosite:ru-blocked"),
            // A future upstream profile the generator has never seen:
            // it must still get a secure variant, from its own rules.
            SourceItem("RUv1-Новый профиль", domains: "geosite:example"),
        };

        var items = ConfigDbHandler.BuildRussiaSecureRoutingItems(0, sources, []);

        await items.Count.Should().BeEqualTo(4);
        await items.Select(item => item.Remarks).SequenceEqual(new[]
        {
            "ru-всё-защищенный",
            "ru-всё, кроме РФ-защищенный",
            "ru-заблокированные-защищенный",
            "RUv1-Новый профиль-защищенный",
        }).Should().BeTrue();
        foreach (var item in items)
        {
            var rules = JsonUtils.Deserialize<List<RulesItem>>(item.RuleSet);
            await (rules is not null && rules.Count == 2).Should().BeTrue();
            var first = rules![0];
            await first.OutboundTag.Should().BeEqualTo("block");
            await first.Domain!.SequenceEqual(new[]
            {
                "ext:security.dat:malware",
                "ext:security.dat:phishing",
                "ext:security.dat:cryptominers",
            }).Should().BeTrue();
            // Upstream rule is preserved verbatim after the block rule.
            await rules[1].Remarks.Should().BeEqualTo("upstream");
        }
        // Per-profile settings are carried over from the source profile.
        await items[1].DomainStrategy.Should().BeEqualTo("IPOnDemand");
        await items.All(item => !item.IsActive).Should().BeTrue();
    }

    [Test]
    public async Task BuildRussiaSecureRoutingItems_SkipsAlreadyPresentProfiles()
    {
        var sources = new[]
        {
            SourceItem("RUv1-Всё", domains: "geosite:google"),
            SourceItem("RUv1-Заблокированное", domains: "geosite:ru-blocked"),
        };
        var existing = new List<RoutingItem>
        {
            new() { Remarks = "ru-всё-защищенный" },
        };

        var items = ConfigDbHandler.BuildRussiaSecureRoutingItems(10, sources, existing);

        await items.Count.Should().BeEqualTo(1);
        await items[0].Remarks.Should().BeEqualTo("ru-заблокированные-защищенный");
        await items[0].Sort.Should().BeEqualTo(11);
    }

    [Test]
    public async Task BuildRussiaSecureRoutingItems_DoesNotDoubleProtect()
    {
        var alreadySecure = ConfigDbHandler.CreateSecurityBlockRule();
        var source = new RoutingItem
        {
            Remarks = "RUv1-Всё",
            RuleSet = JsonUtils.Serialize(new List<RulesItem> { alreadySecure }, false),
        };

        var items = ConfigDbHandler.BuildRussiaSecureRoutingItems(0, [source], []);

        await items.Count.Should().BeEqualTo(1);
        var rules = JsonUtils.Deserialize<List<RulesItem>>(items[0].RuleSet);
        await rules!.Count.Should().BeEqualTo(1);
    }
}
