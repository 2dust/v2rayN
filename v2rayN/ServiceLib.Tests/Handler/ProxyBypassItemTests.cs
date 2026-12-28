namespace ServiceLib.Tests.Handler;

public class ProxyBypassItemTests
{
    [Test]
    public async Task Preview_ShouldShowOnlyMissingAddressesInWindowsOrder()
    {
        var preview = ProxyBypassItem.Preview("localhost; *.example ;10.*",
            " <LOCAL> ; LOCALHOST; *.Example; ; internal.test ;10.*; INTERNAL.test; 192.168.*;");

        await string.Join(';', preview.Select(item => item.Address)).Should().BeEqualTo("internal.test;192.168.*");
        await ProxyBypassItem.AppendSelected("localhost; *.example ;10.*", preview).Should().BeEqualTo("localhost; *.example ;10.*");
    }

    [Test]
    public async Task Import_ShouldRespectSelectionAndRecheckManualEdits()
    {
        var preview = ProxyBypassItem.Preview("localhost", "first.test;skip.test;last.test");
        preview[0].IsSelected = preview[2].IsSelected = true;

        var result = ProxyBypassItem.AppendSelected("localhost; FIRST.test;", preview);
        await result.Should().BeEqualTo("localhost; FIRST.test;last.test");
        await ProxyBypassItem.AppendSelected(result, preview).Should().BeEqualTo(result);
    }

    [Test]
    public async Task Import_ShouldHandleEmptyLists()
    {
        await ProxyBypassItem.Preview("", null).Count.Should().BeEqualTo(0);
        var preview = ProxyBypassItem.Preview("", ";<local>;only.test;");
        preview.Single().IsSelected = true;

        await ProxyBypassItem.AppendSelected("", preview).Should().BeEqualTo("only.test");
    }
}
