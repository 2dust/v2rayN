using Avalonia.Input.Platform;

namespace v2rayN.Desktop.Common;

internal class AvaUtils
{
    public static async Task<string?> GetClipboardData(Window owner)
    {
        try
        {
            var clipboard = TopLevel.GetTopLevel(owner)?.Clipboard;
            if (clipboard == null)
            {
                return null;
            }

            return await clipboard.TryGetTextAsync();
        }
        catch
        {
            return null;
        }
    }

    public static async Task SetClipboardData(Visual? visual, string strData)
    {
        try
        {
            var clipboard = TopLevel.GetTopLevel(visual)?.Clipboard;
            if (clipboard == null)
            {
                return;
            }

            await clipboard.SetTextAsync(strData);
        }
        catch
        {
        }
    }

    public static WindowIcon GetAppIcon(ESysProxyType sysProxyType)
    {
        var index = (int)sysProxyType + 1;
        var fileName = Utils.GetPath($"NotifyIcon{index}.ico");
        if (File.Exists(fileName))
        {
            return new(fileName);
        }

        var uri = new Uri(Path.Combine(Global.AvaAssets, $"NotifyIcon{index}.ico"));
        using var stream = AssetLoader.Open(uri);
        using var bitmap = new Bitmap(stream);
        return new(bitmap);
    }

    public static WindowIcon GetTunTrayIcon(WindowIcon appIcon)
    {
        using var stream = new MemoryStream();
        appIcon.Save(stream);
        stream.Position = 0;
        using var source = new Bitmap(stream);
        using var bitmap = new RenderTargetBitmap(source.PixelSize, new Vector(96, 96));
        using (var drawing = bitmap.CreateDrawingContext())
        {
            drawing.DrawImage(source, new Rect(bitmap.Size));
            var diameter = Math.Min(bitmap.Size.Width, bitmap.Size.Height) * 0.38;
            var top = bitmap.Size.Height - diameter;
            var border = diameter * 0.15;
            var outline = new SolidColorBrush(Color.FromRgb(53, 36, 7));
            var fill = new SolidColorBrush(Color.FromRgb(255, 176, 46));
            drawing.DrawEllipse(outline, null, new Rect(0, top, diameter, diameter));
            drawing.DrawEllipse(fill, null, new Rect(border, top + border, diameter - border * 2, diameter - border * 2));
        }
        return new(bitmap);
    }
}
