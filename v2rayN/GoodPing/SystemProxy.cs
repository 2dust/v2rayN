using ServiceLib.Handler.SysProxy;

namespace GoodPing;

internal static class SystemProxy
{
    private const string Exceptions = "localhost;127.*;10.*;172.16.*;172.17.*;172.18.*;172.19.*;172.20.*;172.21.*;172.22.*;172.23.*;172.24.*;172.25.*;172.26.*;172.27.*;172.28.*;172.29.*;172.30.*;172.31.*;192.168.*";

    public static void Set(int port)
    {
        if (OperatingSystem.IsWindows())
        {
            ProxySettingWindows.SetProxy($"127.0.0.1:{port}", Exceptions, 2);
        }
    }

    public static void Clear()
    {
        if (OperatingSystem.IsWindows())
        {
            ProxySettingWindows.UnsetProxy();
        }
    }
}
