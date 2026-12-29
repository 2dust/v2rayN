using Microsoft.Win32;

namespace GoodPing;

internal static class Support
{
    public const string Id = "Goodping";

    /// <summary>Opens the chat in Telegram, or its page when Telegram isn't installed.</summary>
    public static void Open()
    {
        var installed = false;
        if (OperatingSystem.IsWindows())
        {
            using var key = Registry.ClassesRoot.OpenSubKey("tg");
            installed = key is not null;
        }
        var link = installed ? $"tg://resolve?domain={Id}" : $"https://t.me/{Id}";
        try
        {
            using var process = Process.Start(new ProcessStartInfo(link) { UseShellExecute = true });
        }
        catch (System.ComponentModel.Win32Exception e)
        {
            // The id stands in the pop-up as well.
            Trace.WriteLine(e);
        }
    }
}
