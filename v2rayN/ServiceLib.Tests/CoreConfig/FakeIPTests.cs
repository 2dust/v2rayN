namespace ServiceLib.Tests.CoreConfig;

public class FakeIPTests
{
    [Test]
    [Arguments(null, "fc00::/18", 65535L)]
    [Arguments(" 2001:2::/48 ", "2001:2::/48", 65535L)]
    [Arguments("fc00::/120", "fc00::/120", 255L)]
    [Arguments("fc00::/127", "fc00::/127", 1L)]
    public async Task IPv6Range_ShouldUseAnXrayCompatiblePoolSize(string? input, string expectedRange, long expectedSize)
    {
        var valid = FakeIPUtils.TryParseIPv6Range(input, out var range, out var size);

        await valid.Should().BeTrue();
        await range.Should().BeEqualTo(expectedRange);
        await size.Should().BeEqualTo(expectedSize);
    }

    [Test]
    [Arguments("198.18.0.0/15")]
    [Arguments("not-a-network")]
    [Arguments("fc00::/128")]
    public async Task IPv6Range_ShouldRejectInvalidOrSingleAddressPools(string input)
    {
        await FakeIPUtils.TryParseIPv6Range(input, out _, out _).Should().BeFalse();
    }

    [Test]
    public async Task OldDnsSettings_ShouldKeepIPv6FakeIPDisabled()
    {
        var settings = JsonUtils.Deserialize<SimpleDNSItem>("""
            { "FakeIP": true, "FakeIPRange": "198.18.0.0/15" }
            """)!;

        await (settings.FakeIPv6 == true).Should().BeFalse();
        await settings.FakeIPRange.Should().BeEqualTo("198.18.0.0/15");
    }

    [Test]
    public async Task DnsSettings_ShouldRoundTripBothAddressRanges()
    {
        var settings = new SimpleDNSItem
        {
            FakeIP = true,
            FakeIPRange = "198.18.0.0/15",
            FakeIPv6 = true,
            FakeIPv6Range = "2001:2::/48",
        };

        var restored = JsonUtils.Deserialize<SimpleDNSItem>(JsonUtils.Serialize(settings))!;

        await restored.FakeIP.Should().BeEqualTo(true);
        await restored.FakeIPRange.Should().BeEqualTo(settings.FakeIPRange);
        await restored.FakeIPv6.Should().BeEqualTo(true);
        await restored.FakeIPv6Range.Should().BeEqualTo(settings.FakeIPv6Range);
    }

    [Test]
    public async Task AppConfig_ShouldRoundTripIPv6Settings()
    {
        var config = CoreConfigTestFactory.CreateConfig();
        config.SimpleDNSItem.FakeIPv6 = true;
        config.SimpleDNSItem.FakeIPv6Range = "2001:2::/48";

        var restored = JsonUtils.Deserialize<Config>(JsonUtils.Serialize(config))!;

        await restored.Should().NotBeNull();
        await restored.SimpleDNSItem.FakeIPv6.Should().BeEqualTo(true);
        await restored.SimpleDNSItem.FakeIPv6Range.Should().BeEqualTo("2001:2::/48");
    }

    [Test]
    public async Task DisabledFakeIP_ShouldNotCreateEitherPool()
    {
        foreach (var coreType in new[] { ECoreType.Xray, ECoreType.sing_box })
        {
            var context = CoreConfigTestFactory.CreateFakeIpContext(coreType, true, false);
            context.AppConfig.SimpleDNSItem.FakeIP = false;
            var result = coreType == ECoreType.Xray
                ? new CoreConfigV2rayService(context).GenerateClientConfigContent()
                : new CoreConfigSingboxService(context).GenerateClientConfigContent();

            await result.Success.Should().BeTrue();
            var root = JsonUtils.ParseJson(result.Data!.ToString())!;
            await root["fakedns"].Should().BeNull();
            await root["dns"]!["servers"]!.AsArray()
                .Any(server => server is JsonObject obj && obj["type"]?.GetValue<string>() == "fakeip")
                .Should().BeFalse();
        }
    }
}
