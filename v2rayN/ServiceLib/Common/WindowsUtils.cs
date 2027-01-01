using CliWrap;
using CliWrap.Exceptions;
using Microsoft.Win32;

namespace ServiceLib.Common;

[SupportedOSPlatform("windows")]
internal static class WindowsUtils
{
    private static readonly string _tag = "WindowsUtils";

    public static string? RegReadValue(string path, string name, string def)
    {
        RegistryKey? regKey = null;
        try
        {
            regKey = Registry.CurrentUser.OpenSubKey(path, false);
            var value = regKey?.GetValue(name) as string;
            return value.IsNullOrEmpty() ? def : value;
        }
        catch (Exception ex)
        {
            Logging.SaveLog(_tag, ex);
        }
        finally
        {
            regKey?.Close();
        }
        return def;
    }

    public static void RegWriteValue(string path, string name, object value)
    {
        RegistryKey? regKey = null;
        try
        {
            regKey = Registry.CurrentUser.CreateSubKey(path);
            if (value.ToString().IsNullOrEmpty())
            {
                regKey?.DeleteValue(name, false);
            }
            else
            {
                regKey?.SetValue(name, value);
            }
        }
        catch (Exception ex)
        {
            Logging.SaveLog(_tag, ex);
        }
        finally
        {
            regKey?.Close();
        }
    }

    public static async Task RemoveTunDevice(CancellationToken cancellationToken = default)
    {
        const int errorNoSuchDevInst = unchecked((int)0xE000020B); // SetupAPI ERROR_NO_SUCH_DEVINST
        var tunNameList = new List<string> { "wintunsingbox_tun", "xray_tun" };
        foreach (var tunName in tunNameList)
        {
            try
            {
                var sum = MD5.HashData(Encoding.UTF8.GetBytes(tunName));
                var guid = new Guid(sum);
                var pnpUtilPath = Path.Combine(Environment.SystemDirectory, "pnputil.exe");
                var deviceId = $@"SWD\Wintun\{guid:B}";

                await Cli.Wrap(pnpUtilPath)
                    .WithArguments(["/remove-device", deviceId])
                    .ExecuteAsync(cancellationToken);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (CommandExecutionException ex) when (ex.ExitCode == errorNoSuchDevInst)
            {
                // Both cores are checked, so one of the devices may already be absent.
            }
            catch (Exception ex)
            {
                Logging.SaveLog(_tag, ex);
            }
        }
    }
}
