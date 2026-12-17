namespace ServiceLib.Tests.Common;

public class ParseSystemHostsTests
{
    private static Dictionary<string, string> ParseHosts(string content)
    {
        var tempFile = Path.GetTempFileName();
        try
        {
            File.WriteAllText(tempFile, content);
            return Utils.GetSystemHosts(tempFile);
        }
        finally
        {
            File.Delete(tempFile);
        }
    }

    [Test]
    public async Task CanonicalNameAndAliases_ShouldAllMapToTheAddress()
    {
        var map = ParseHosts("192.168.1.10 nas.lan nas\n::1\tlocalhost ip6-localhost ip6-loopback");

        await map.Count.Should().BeEqualTo(5);
        await map["nas.lan"].Should().BeEqualTo("192.168.1.10");
        await map["nas"].Should().BeEqualTo("192.168.1.10");
        await map["localhost"].Should().BeEqualTo("::1");
        await map["ip6-localhost"].Should().BeEqualTo("::1");
        await map["ip6-loopback"].Should().BeEqualTo("::1");
    }

    [Test]
    public async Task InlineComment_ShouldNotBecomeAnAlias()
    {
        var map = ParseHosts("10.0.0.2 printer.lan printer # office printer");

        await map.Count.Should().BeEqualTo(2);
        await map["printer.lan"].Should().BeEqualTo("10.0.0.2");
        await map["printer"].Should().BeEqualTo("10.0.0.2");
    }

    [Test]
    public async Task CommentsInvalidAddressesAndSingleTokenLines_ShouldBeIgnored()
    {
        var map = ParseHosts("# 1.2.3.4 commented.example\r\nnot-an-ip example.com\r\n10.0.0.3\r\n\r\n10.0.0.4 kept.example");

        await map.Count.Should().BeEqualTo(1);
        await map["kept.example"].Should().BeEqualTo("10.0.0.4");
    }
}
