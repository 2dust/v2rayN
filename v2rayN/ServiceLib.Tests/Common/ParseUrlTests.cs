namespace ServiceLib.Tests.Common;

public class ParseUrlTests
{
    [Test]
    [Arguments("2001:4860:4860::8888", "2001:4860:4860::8888", 0)]
    [Arguments("::1", "::1", 0)]
    [Arguments("2606:4700:4700::abcd", "2606:4700:4700::abcd", 0)]
    [Arguments("[2001:4860:4860::8888]:53", "[2001:4860:4860::8888]", 53)]
    [Arguments("8.8.8.8:5353", "8.8.8.8", 5353)]
    [Arguments("dns.google:853", "dns.google", 853)]
    public async Task ParseUrl_WithoutScheme_ShouldSplitPortOnlyWhenPresent(string url, string domain, int port)
    {
        var (parsedDomain, scheme, parsedPort, _) = Utils.ParseUrl(url);

        await parsedDomain.Should().BeEqualTo(domain);
        await scheme.Should().BeEqualTo(string.Empty);
        await parsedPort.Should().BeEqualTo(port);
    }
}
