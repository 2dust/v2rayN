namespace ServiceLib.Tests.Handler;

public class NodeValidatorTests
{
    [Test]
    [Arguments(nameof(ETransport.kcp))]
    [Arguments(nameof(ETransport.xhttp))]
    [Arguments(nameof(ETransport.xdrive))]
    public async Task Validate_SingboxWithXrayOnlyTransport_ShouldFail(string network)
    {
        var result = NodeValidator.Validate(CreateVlessNode(network), ECoreType.sing_box);

        await result.Success.Should().BeFalse();
    }

    [Test]
    [Arguments(nameof(ETransport.ws))]
    [Arguments(nameof(ETransport.xdrive))]
    public async Task Validate_SupportedTransport_ShouldPass(string network)
    {
        var coreType = network == nameof(ETransport.xdrive) ? ECoreType.Xray : ECoreType.sing_box;

        var result = NodeValidator.Validate(CreateVlessNode(network), coreType);

        await result.Success.Should().BeTrue();
    }

    [Test]
    [Arguments(ECoreType.sing_box, "mldsa65-verify-key", true)]
    [Arguments(ECoreType.sing_box, "", false)]
    [Arguments(ECoreType.Xray, "mldsa65-verify-key", false)]
    public async Task Validate_RealityWithMldsa65Verify_ShouldWarnOnlyForSingbox(
        ECoreType coreType, string mldsa65Verify, bool expectWarning)
    {
        var node = CreateVlessNode(nameof(ETransport.raw));
        node.StreamSecurity = Global.StreamSecurityReality;
        node.PublicKey = "public-key";
        node.Mldsa65Verify = mldsa65Verify;

        var result = NodeValidator.Validate(node, coreType);

        await result.Success.Should().BeTrue();
        await result.Warnings.Any(w => w.Contains(ResUI.TbMldsa65Verify)).Should().BeEqualTo(expectWarning);
    }

    private static ProfileItem CreateVlessNode(string network)
    {
        var node = new ProfileItem
        {
            IndexId = $"vless-{network}",
            ConfigType = EConfigType.VLESS,
            Remarks = network,
            Address = "127.0.0.1",
            Port = 443,
            Password = "01234567-89ab-cdef-0123-456789abcdef",
            Network = network,
        };
        node.SetProtocolExtra(new ProtocolExtraItem { VlessEncryption = Global.None });
        return node;
    }
}
