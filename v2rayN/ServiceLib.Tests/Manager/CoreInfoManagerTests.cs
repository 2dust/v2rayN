namespace ServiceLib.Tests.Manager;

public class CoreInfoManagerTests
{
    [Test]
    public async Task DesktopUpdateMetadataDoesNotOfferManualOnlyLinuxArchitectures()
    {
        var app = new CoreInfoManager().GetCoreInfo(ECoreType.v2rayN)!;

        await app.GetLinuxDownloadUrl(Architecture.RiscV64).Should().BeNull();
        await app.GetLinuxDownloadUrl(Architecture.LoongArch64).Should().BeNull();
    }

    [Test]
    [Arguments(Architecture.X64, "v2rayN-linux-64.zip")]
    [Arguments(Architecture.Arm64, "v2rayN-linux-arm64.zip")]
    public async Task DesktopUpdateMetadataOffersTheExactLinuxArchive(Architecture architecture, string asset)
    {
        var app = new CoreInfoManager().GetCoreInfo(ECoreType.v2rayN)!;

        await app.GetLinuxDownloadUrl(architecture).Should().BeEqualTo($"https://github.com/MahmoodShbni/v2rayN/releases/download/{{0}}/{asset}");
    }

    [Test]
    [Arguments(ECoreType.Xray, "Xray-linux-riscv64.zip", "Xray-linux-loong64.zip")]
    [Arguments(ECoreType.mihomo, "mihomo-linux-riscv64-{0}.gz", "mihomo-linux-loong64-abi2-{0}.gz")]
    [Arguments(ECoreType.sing_box, "sing-box-{1}-linux-riscv64.tar.gz", "sing-box-{1}-linux-loong64.tar.gz")]
    public async Task CoreUpdateMetadataStillOffersLinuxArchitecturePackages(
        ECoreType type, string riscv64Asset, string loong64Asset)
    {
        var core = new CoreInfoManager().GetCoreInfo(type)!;

        await core.GetLinuxDownloadUrl(Architecture.RiscV64)!.Split('/')[^1].Should().BeEqualTo(riscv64Asset);
        await core.GetLinuxDownloadUrl(Architecture.LoongArch64)!.Split('/')[^1].Should().BeEqualTo(loong64Asset);
    }
}
