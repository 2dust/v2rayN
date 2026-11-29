using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Media.Imaging;

namespace v2rayN.Manager;

public sealed partial class WindowsManager
{
    private static readonly Lazy<WindowsManager> instance = new(() => new());
    public static WindowsManager Instance => instance.Value;
    private static readonly string _tag = "WindowsHandler";

    public async Task<Icon> GetNotifyIcon(Config config)
    {
        try
        {
            var icon = await GetNotifyIcon4Routing(config) ?? LoadNotifyIcon(config.SystemProxyItem.SysProxyType);
            if (!config.TunModeItem.EnableTun)
            {
                return icon;
            }

            using (icon)
            using (var bitmap = icon.ToBitmap())
            {
                using (var graphics = Graphics.FromImage(bitmap))
                {
                    graphics.SmoothingMode = SmoothingMode.AntiAlias;
                    var diameter = Math.Min(bitmap.Width, bitmap.Height) * 0.38f;
                    var top = bitmap.Height - diameter;
                    var border = diameter * 0.15f;
                    using var outline = new SolidBrush(Color.FromArgb(53, 36, 7));
                    using var fill = new SolidBrush(Color.FromArgb(255, 176, 46));
                    graphics.FillEllipse(outline, 0, top, diameter, diameter);
                    graphics.FillEllipse(fill, border, top + border, diameter - border * 2, diameter - border * 2);
                }
                return CreateNotifyIcon(bitmap);
            }
        }
        catch (Exception ex)
        {
            Logging.SaveLog(_tag, ex);
            return (Icon)Properties.Resources.NotifyIcon1.Clone();
        }
    }

    private static Icon LoadNotifyIcon(ESysProxyType sysProxyType)
    {
        var index = (int)sysProxyType + 1;
        var fileName = Utils.GetPath($"NotifyIcon{index}.ico");
        if (File.Exists(fileName))
        {
            return new Icon(fileName);
        }

        var icon = index switch
        {
            2 => Properties.Resources.NotifyIcon2,
            3 => Properties.Resources.NotifyIcon3,
            4 => Properties.Resources.NotifyIcon4,
            _ => Properties.Resources.NotifyIcon1,
        };
        return (Icon)icon.Clone();
    }

    public System.Windows.Media.ImageSource GetAppIcon(Config config)
    {
        var index = (int)config.SystemProxyItem.SysProxyType + 1;
        return BitmapFrame.Create(new Uri($"pack://application:,,,/Resources/NotifyIcon{index}.ico", UriKind.RelativeOrAbsolute));
    }

    private async Task<Icon?> GetNotifyIcon4Routing(Config config)
    {
        try
        {
            var item = await ConfigDbHandler.GetDefaultRouting();
            if (item == null || item.CustomIcon.IsNullOrEmpty() || !File.Exists(item.CustomIcon))
            {
                return null;
            }

            var color = ColorTranslator.FromHtml("#3399CC");
            var index = (int)config.SystemProxyItem.SysProxyType;
            if (index > 0)
            {
                color = (new[] { Color.Red, Color.Purple, Color.DarkGreen, Color.Orange, Color.DarkSlateBlue, Color.RoyalBlue })[index - 1];
            }

            var width = 128;
            var height = 128;

            using var bitmap = new Bitmap(width, height);
            using var customIcon = new Bitmap(item.CustomIcon);
            using (var graphics = Graphics.FromImage(bitmap))
            {
                using var drawBrush = new SolidBrush(color);
                graphics.SmoothingMode = SmoothingMode.AntiAlias;
                graphics.DrawImage(customIcon, 0, 0, width, height);
                graphics.FillEllipse(drawBrush, width / 2, width / 2, width / 2, width / 2);
            }
            return CreateNotifyIcon(bitmap);
        }
        catch (Exception ex)
        {
            Logging.SaveLog(_tag, ex);
            return null;
        }
    }

    private static Icon CreateNotifyIcon(Bitmap bitmap)
    {
        var handle = bitmap.GetHicon();
        try
        {
            using var icon = Icon.FromHandle(handle);
            return (Icon)icon.Clone();
        }
        finally
        {
            DestroyIcon(handle);
        }
    }

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool DestroyIcon(IntPtr handle);

    public void RegisterGlobalHotkey(Config config, Action<EGlobalHotkey> handler, Action<bool, string>? update)
    {
        HotkeyManager.Instance.UpdateViewEvent += update;
        HotkeyManager.Instance.HotkeyTriggerEvent += handler;
        HotkeyManager.Instance.Load();
    }
}
