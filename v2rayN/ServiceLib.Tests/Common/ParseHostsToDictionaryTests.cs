namespace ServiceLib.Tests.Common;

public class ParseHostsToDictionaryTests
{
    [Test]
    public async Task SpaceSeparatedLine_ShouldBeParsed()
    {
        var map = Utils.ParseHostsToDictionary("example.com 1.1.1.1");

        await map.Count.Should().BeEqualTo(1);
        await string.Join(",", map["example.com"]).Should().BeEqualTo("1.1.1.1");
    }

    [Test]
    public async Task TabSeparatedLine_ShouldBeParsed()
    {
        var map = Utils.ParseHostsToDictionary("example.com\t1.1.1.1\t\t1.0.0.1");

        await map.Count.Should().BeEqualTo(1);
        await string.Join(",", map["example.com"]).Should().BeEqualTo("1.1.1.1,1.0.0.1");
    }

    [Test]
    public async Task CommentsAndSingleTokenLines_ShouldBeIgnored()
    {
        var map = Utils.ParseHostsToDictionary("# comment\r\nexample.com\r\n\r\ndns.google\t8.8.8.8");

        await map.Count.Should().BeEqualTo(1);
        await map.ContainsKey("dns.google").Should().BeTrue();
    }

    [Test]
    [Arguments("example.com 1.1.1.1 # home", "1.1.1.1")]
    [Arguments("example.com 1.1.1.1 1.0.0.1 #home", "1.1.1.1,1.0.0.1")]
    [Arguments("example.com\ttarget.com\t# 1.1.1.1", "target.com")]
    [Arguments("example.com 1.1.1.1 #1", "1.1.1.1")]
    [Arguments("example.com #3", "#3")]
    [Arguments("example.com #3 # blocked", "#3")]
    public async Task TrailingComment_ShouldBeIgnored(string line, string expected)
    {
        var map = Utils.ParseHostsToDictionary(line);

        await string.Join(",", map["example.com"]).Should().BeEqualTo(expected);
    }

    [Test]
    public async Task CommentWithoutValue_ShouldBeIgnored()
    {
        var map = Utils.ParseHostsToDictionary("example.com # todo");

        await map.Count.Should().BeEqualTo(0);
    }
}
