namespace ServiceLib.Services.CoreConfig;

internal static class CoreConfigNaiveService
{
    public static RetResult Generate(ProfileItem node, int port)
    {
        if (node.ConfigType != EConfigType.Naive || node.Password.IsNullOrEmpty()
            || node.Port is <= 0 or > 65535 || port is <= 0 or > 65535
            || Uri.CheckHostName(node.Address) == UriHostNameType.Unknown
            || (node.Sni.IsNotEmpty() && Uri.CheckHostName(node.Sni) != UriHostNameType.Dns))
        {
            return new RetResult(false, ResUI.CheckServerSettings);
        }

        // Native NaiveProxy cannot enforce sing-box certificate pins or custom ECH settings.
        if (node.Cert.IsNotEmpty() || node.CertSha.IsNotEmpty() || node.EchConfigList.IsNotEmpty())
        {
            var setting = node.EchConfigList.IsNotEmpty() ? ResUI.TbEchConfigList : ResUI.TbCertPinning;
            return new RetResult(false, string.Format(ResUI.MsgOptionsConflict, ECoreType.naiveproxy, setting));
        }

        var extra = node.GetProtocolExtra();
        var scheme = extra.NaiveQuic == true ? "quic" : "https";
        var user = Uri.EscapeDataString(node.Username ?? string.Empty);
        var password = Uri.EscapeDataString(node.Password);
        var address = Uri.CheckHostName(node.Address) == UriHostNameType.IPv6
            ? $"[{node.Address.Trim('[', ']')}]"
            : node.Address;
        var host = node.Sni.IsNotEmpty() ? node.Sni : address;
        var config = new JsonObject
        {
            ["listen"] = $"socks://{Global.Loopback}:{port}",
            ["proxy"] = $"{scheme}://{user}:{password}@{host}:{node.Port}"
        };
        if (!host.Equals(address, StringComparison.OrdinalIgnoreCase))
        {
            config["host-resolver-rules"] = $"MAP {host} {address}";
        }
        if (extra.InsecureConcurrency > 0)
        {
            config["insecure-concurrency"] = extra.InsecureConcurrency.Value;
        }

        return new RetResult(true, null, config.ToJsonString());
    }
}
