namespace ServiceLib.Handler.Builder;

public static class InsecureNodeChecker
{
    private static readonly string[] PrivateDomains =
        ["lan", "localdomain", "example", "invalid", "localhost", "test", "local", "home.arpa", "internal"];

    public static bool IsInsecure(ProfileItem profile, ECoreType coreType)
    {
        if (coreType != ECoreType.Xray || profile.ConfigType is not (EConfigType.VLESS or EConfigType.Trojan))
        {
            return false;
        }

        if (profile.StreamSecurity is Global.StreamSecurity or Global.StreamSecurityReality)
        {
            return false;
        }

        if (WhisperMask.IsSecure(profile))
        {
            return false;
        }

        if (profile.ConfigType == EConfigType.VLESS)
        {
            var encryption = profile.GetProtocolExtra().VlessEncryption;
            if (!string.IsNullOrEmpty(encryption) && encryption != Global.None)
            {
                return false;
            }
        }

        var host = profile.Address?.Trim();
        if (string.IsNullOrEmpty(host))
        {
            return false;
        }

        if (host.StartsWith('[') && host.EndsWith(']'))
        {
            host = host[1..^1];
        }

        if (IPAddress.TryParse(host, out var address))
        {
            if (address.IsIPv4MappedToIPv6)
            {
                address = address.MapToIPv4();
            }
            var bytes = address.GetAddressBytes();
            return !Utils.IsPrivateNetwork(address.ToString())
                && !(address.AddressFamily == AddressFamily.InterNetwork && bytes[0] == 169 && bytes[1] == 254);
        }

        var domain = host.TrimEnd('.');
        if (!domain.Contains('.') || Uri.CheckHostName(domain) != UriHostNameType.Dns)
        {
            return false;
        }

        return !PrivateDomains.Any(suffix => domain.Equals(suffix, StringComparison.OrdinalIgnoreCase)
            || domain.EndsWith("." + suffix, StringComparison.OrdinalIgnoreCase));
    }
}
