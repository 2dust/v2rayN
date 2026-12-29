namespace ServiceLib.Tests.Common;

public class Base64Tests
{
    [Test]
    [Arguments("dmxlc3M6Ly9hP2I/Yz4+", "vless://a?b?c>>")]
    [Arguments("dmxlc3M6Ly9hP2I_Yz4-", "vless://a?b?c>>")]
    [Arguments("dmxlc3M6Ly9hYg==", "vless://ab")]
    [Arguments("dmxlc3M6Ly9hYg", "vless://ab")]
    [Arguments("dmxlc3M6\r\nLy9hYg\r\n", "vless://ab")]
    public async Task IsBase64String_ShouldAcceptWhatBase64DecodeReads(string text, string decoded)
    {
        await Utils.IsBase64String(text).Should().BeTrue();
        await Utils.Base64Decode(text).Should().BeEqualTo(decoded);
    }

    [Test]
    [Arguments("")]
    [Arguments("vless://ab")]
    [Arguments("proxies:\n  - name: a")]
    [Arguments("dmxlc")]
    public async Task IsBase64String_ShouldRejectOtherText(string text)
    {
        await Utils.IsBase64String(text).Should().BeFalse();
    }
}
