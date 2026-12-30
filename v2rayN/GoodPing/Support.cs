using System.ComponentModel;
using Microsoft.Win32;

namespace GoodPing;

internal static class Support
{
    public const string Id = "goodpiing";

    /// <summary>Opens Telegram, or its page when it isn't installed.</summary>
    public static void Open()
    {
        var installed = false;
        if (OperatingSystem.IsWindows())
        {
            using var key = Registry.ClassesRoot.OpenSubKey("tg");
            installed = key is not null;
        }
        OpenLink(installed ? $"tg://resolve?domain={Id}" : $"https://t.me/{Id}");
    }

    public static void OpenLink(string link)
    {
        try
        {
            using var process = Process.Start(new ProcessStartInfo(link) { UseShellExecute = true });
        }
        catch (Win32Exception e)
        {
            // There is no browser.
            Trace.WriteLine(e);
        }
    }
}
