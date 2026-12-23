using Avalonia.Data.Converters;

namespace v2rayN.Desktop.Converters;

public class LastPingConverter : IValueConverter
{
    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        var val = (long)(value ?? 0L);
        if (val > 0)
        {
            var time = DateTime.FromFileTimeUtc(val).ToLocalTime();
            if ((DateTime.Now - time).Days == 0)
            {
                return time.ToString("HH:mm:ss");
            }
        }
        return null;
    }

    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        return null;
    }
}
