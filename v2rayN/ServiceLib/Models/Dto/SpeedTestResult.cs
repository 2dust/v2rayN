using System.Globalization;

namespace ServiceLib.Models.Dto;

public class SpeedTestResult
{
    public string? IndexId { get; set; }

    public string? Delay { get; set; }

    public string? Speed { get; set; }

    // The progress string also feeds sorting and the Web API. Round only for display.
    public static string SpeedFromBytesPerSecond(double bytesPerSecond)
        => ((decimal)bytesPerSecond / 1_000_000m).ToString(CultureInfo.InvariantCulture);

    public static decimal? ParseSpeed(string? value)
        => decimal.TryParse(value, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var speed) ? speed : null;

    public static string FormatSpeed(decimal speed)
        => speed is > 0 and < 0.01m ? $"<{0.01m:F2}" : speed.ToString("F2");

    public string? IpInfo { get; set; }
}
