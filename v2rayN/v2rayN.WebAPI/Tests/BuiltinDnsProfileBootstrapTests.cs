using ServiceLib.Helper;

namespace v2rayN.WebAPI.Tests;

public class BuiltinDnsProfileBootstrapTests
{
    [Test]
    public async Task EmptyDnsTableGetsExactlyOneDisabledXrayAndSingboxProfile()
    {
        var result = await Ensure([]);
        await AssertBuiltinPair(result.Rows);
        await result.SavedTypes.Count.Should().BeEqualTo(2);
        await result.Rows.All(item => !item.Enabled).Should().BeTrue();
        await result.Rows.Single(item => item.CoreType == ECoreType.Xray).Remarks.Should().BeEqualTo("V2ray");
        await result.Rows.Single(item => item.CoreType == ECoreType.sing_box).Remarks.Should().BeEqualTo("sing-box");
    }

    [Test]
    public async Task XrayOnlyStateAddsSingboxWithoutReplacingXray()
    {
        var xray = Existing(ECoreType.Xray, "xray-id", "preserved xray", enabled: true);
        var result = await Ensure([xray]);
        await AssertBuiltinPair(result.Rows);
        await (result.Rows.Single(item => item.CoreType == ECoreType.Xray) == xray).Should().BeTrue();
        await result.SavedTypes.SequenceEqual(new[] { ECoreType.sing_box }).Should().BeTrue();
        await (xray.Remarks == "preserved xray" && xray.Enabled).Should().BeTrue();
        var singbox = result.Rows.Single(item => item.CoreType == ECoreType.sing_box);
        await (!singbox.Enabled && singbox.Remarks == "sing-box").Should().BeTrue();
    }

    [Test]
    public async Task SingboxOnlyStateAddsXrayWithoutReplacingSingbox()
    {
        var singbox = Existing(ECoreType.sing_box, "singbox-id", "preserved sing-box", enabled: true);
        var result = await Ensure([singbox]);
        await AssertBuiltinPair(result.Rows);
        await (result.Rows.Single(item => item.CoreType == ECoreType.sing_box) == singbox).Should().BeTrue();
        await result.SavedTypes.SequenceEqual(new[] { ECoreType.Xray }).Should().BeTrue();
        await (singbox.Remarks == "preserved sing-box" && singbox.Enabled).Should().BeTrue();
        var xray = result.Rows.Single(item => item.CoreType == ECoreType.Xray);
        await (!xray.Enabled && xray.Remarks == "V2ray").Should().BeTrue();
    }

    [Test]
    public async Task CompleteDnsStateIsLeftUntouched()
    {
        var xray = Existing(ECoreType.Xray, "xray-id", "custom xray", enabled: true);
        var singbox = Existing(ECoreType.sing_box, "singbox-id", "custom sing-box", enabled: true);
        var result = await Ensure([xray, singbox]);
        await AssertBuiltinPair(result.Rows);
        await result.SavedTypes.Count.Should().BeEqualTo(0);
        await (result.Rows[0] == xray && result.Rows[1] == singbox).Should().BeTrue();
    }

    [Test]
    [NotInParallel]
    public async Task StartupPreservesTunOnlyDnsAndRestoresMissingProfiles()
    {
        var db = SQLiteHelper.Instance;
        db.CreateTable<DNSItem>();
        var before = (await ConfigDbQuery.DNSItems())!.Select(row => row.Id).ToHashSet();
        var item = Existing(ECoreType.Xray, Guid.NewGuid().ToString(), "tun only", enabled: true);
        item.NormalDNS = null;
        item.TunDNS = """{"servers":["https://9.9.9.9/dns-query"]}""";
        try
        {
            await db.InsertAsync(item);
            await ConfigDbHandler.InitBuiltinDNS();
            var rows = (await ConfigDbQuery.DNSItems())!;
            await rows.Single(row => row.Id == item.Id).Enabled.Should().BeTrue();
            await rows.Any(row => row.CoreType == ECoreType.sing_box).Should().BeTrue();
        }
        finally
        {
            foreach (var row in (await ConfigDbQuery.DNSItems())!.Where(row => !before.Contains(row.Id)))
            {
                await db.DeleteAsync(row);
            }
        }
    }

    private static async Task<(List<DNSItem> Rows, List<ECoreType> SavedTypes)> Ensure(List<DNSItem> initial)
    {
        var rows = new List<DNSItem>(initial);
        var savedTypes = new List<ECoreType>();
        await BuiltinDnsProfileBootstrap.EnsureAsync(
            () => Task.FromResult<IReadOnlyList<DNSItem>>(rows.ToArray()),
            (item) =>
            {
                rows.Add(item);
                savedTypes.Add(item.CoreType);
                return Task.FromResult(0);
            });
        return (rows, savedTypes);
    }

    private static async Task AssertBuiltinPair(IReadOnlyList<DNSItem> rows)
    {
        await rows.Count.Should().BeEqualTo(2);
        await rows.Count(item => item.CoreType == ECoreType.Xray).Should().BeEqualTo(1);
        await rows.Count(item => item.CoreType == ECoreType.sing_box).Should().BeEqualTo(1);
    }

    private static DNSItem Existing(ECoreType coreType, string id, string remarks, bool enabled) => new()
    {
        Id = id,
        CoreType = coreType,
        Remarks = remarks,
        Enabled = enabled,
        NormalDNS = "user DNS data",
    };
}
