namespace ServiceLib.Tests.Manager;

public class CoreManagerTests
{
    [Test]
    [NotInParallel]
    [Arguments(false)]
    [Arguments(true)]
    public async Task LoadCore_InvalidMainOrHelperPreservesBothConfigFiles(bool rejectHelper)
    {
        if (!OperatingSystem.IsLinux())
        {
            return;
        }

        // Exit codes stand in for the core validators. No live proxy or elevated command is needed.
        var config = CoreConfig.CoreConfigTestFactory.CreateConfigWithTun(ECoreType.Xray, false);
        var manager = new CoreManager();
        var messages = new List<string>();
        await manager.Init(config, (_, message) =>
        {
            messages.Add(message);
            return Task.CompletedTask;
        });
        var main = CoreInfoManager.Instance.GetCoreInfo(ECoreType.Xray)!;
        var helper = CoreInfoManager.Instance.GetCoreInfo(ECoreType.sing_box)!;
        var original = (main.CoreExes, helper.CoreExes);
        var source = Path.GetTempFileName();
        var folder = Utils.GetBinConfigPath();
        var created = new List<string>();
        try
        {
            foreach (var name in new[] { Global.CoreConfigFileName, Global.CorePreConfigFileName })
            {
                var path = Path.Combine(folder, name);
                if (!File.Exists(path))
                {
                    created.Add(path);
                    await File.WriteAllTextAsync(path, name);
                }
            }
            var before = Directory.GetFiles(folder, "*config*.json").ToDictionary(f => f, File.ReadAllText);
            main.CoreExes = [rejectHelper ? "/usr/bin/true" : "/usr/bin/false"];
            helper.CoreExes = ["/usr/bin/false"];
            await File.WriteAllTextAsync(source, "{}");
            var node = new ProfileItem { ConfigType = EConfigType.Custom, Address = source, IndexId = "test" };
            var context = CoreConfig.CoreConfigTestFactory.CreateContext(config, node, ECoreType.Xray);
            var pre = context with { RunCoreType = ECoreType.sing_box, IsLinux = true };

            await (await manager.LoadCore(context with { IsTunEnabled = false }, pre)).Should().BeFalse();
            await Directory.GetFiles(folder, "*config*.json").Should().BeEquivalentTo(before.Keys, StringComparer.Ordinal);
            foreach (var (path, content) in before)
            {
                await File.ReadAllText(path).Should().BeEqualTo(content);
            }
            var file = rejectHelper ? Global.CorePreConfigFileName : Global.CoreConfigFileName;
            await messages.Any(m => m.Contains(file) && m.Contains(ResUI.ConfigurationFormatIncorrect)).Should().BeTrue();
        }
        finally
        {
            (main.CoreExes, helper.CoreExes) = original;
            File.Delete(source);
            foreach (var path in created)
            {
                File.Delete(path);
            }
        }
    }

    [Test]
    [Arguments(ECoreType.sing_box)]
    [Arguments(ECoreType.mihomo)]
    [Arguments(ECoreType.Xray)]
    public async Task ShouldRunAsSudo_TunLaunchOnNonWindows_RequiresElevation(ECoreType coreType)
    {
        await CoreManager.ShouldRunAsSudo(isTunLaunch: true, coreType, isNonWindows: true).Should().BeTrue();
    }

    [Test]
    public async Task ShouldRunAsSudo_NonTunLaunch_ShouldNotElevate()
    {
        // Regression guard for the macOS TUN failure: the elevation decision must follow
        // the context snapshot that generated the config. A launch whose snapshot has TUN
        // disabled must never elevate, and a launch whose snapshot has TUN enabled must
        // elevate regardless of later changes to the live config.
        await CoreManager.ShouldRunAsSudo(isTunLaunch: false, ECoreType.sing_box, isNonWindows: true).Should().BeFalse();
        await CoreManager.ShouldRunAsSudo(isTunLaunch: false, ECoreType.Xray, isNonWindows: true).Should().BeFalse();
    }

    [Test]
    public async Task ShouldRunAsSudo_OnWindows_ShouldNotElevate()
    {
        await CoreManager.ShouldRunAsSudo(isTunLaunch: true, ECoreType.sing_box, isNonWindows: false).Should().BeFalse();
    }

    [Test]
    [Arguments(ECoreType.v2fly)]
    [Arguments(ECoreType.hysteria)]
    [Arguments(null)]
    public async Task ShouldRunAsSudo_UnsupportedCoreType_ShouldNotElevate(ECoreType? coreType)
    {
        await CoreManager.ShouldRunAsSudo(isTunLaunch: true, coreType, isNonWindows: true).Should().BeFalse();
    }
}
