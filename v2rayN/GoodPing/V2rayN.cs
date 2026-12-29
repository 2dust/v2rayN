using Microsoft.Win32;

namespace ServiceLib.Common;

// What the two linked files of v2rayN use from the rest of it.

internal static class WindowsUtils
{
    [SupportedOSPlatform("windows")]
    public static void RegWriteValue(string path, string name, object value)
    {
        using var key = Registry.CurrentUser.CreateSubKey(path);
        key.SetValue(name, value);
    }
}

internal static class Logging
{
    public static void SaveLog(string text)
    {
        Trace.WriteLine(text);
    }
}

internal static class StringExtensions
{
    public static bool IsNullOrEmpty(this string? value)
    {
        return string.IsNullOrEmpty(value);
    }
}
