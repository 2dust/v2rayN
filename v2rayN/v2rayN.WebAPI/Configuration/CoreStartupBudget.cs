using System.Globalization;

namespace v2rayN.WebAPI.Configuration;

internal sealed class CoreStartupBudget
{
    internal const string Key = "V2RAYN_WEB_CORE_START_TIMEOUT_SECONDS";
    private const int DefaultSeconds = 3;
    private readonly TimeSpan _extra;

    public CoreStartupBudget(string? value)
    {
        var seconds = DefaultSeconds;
        if (!string.IsNullOrWhiteSpace(value)
            && !int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out seconds))
        {
            throw new ArgumentException($"{Key} must be a 32-bit integer in seconds (clamped to 1-300).");
        }
        seconds = Math.Clamp(seconds, 1, 300);
        Listener = TimeSpan.FromSeconds(seconds);
        // Keep the original allowance for initialization outside the listener wait.
        _extra = TimeSpan.FromSeconds(Math.Max(0, seconds - DefaultSeconds));
    }

    public TimeSpan Listener { get; }
    public TimeSpan Launcher => TimeSpan.FromSeconds(30) + _extra;
    public static TimeSpan OwnerRelease => TimeSpan.FromSeconds(35);
    public TimeSpan Restart => OwnerRelease + _extra;
    public TimeSpan UpdateHealth => TimeSpan.FromSeconds(60) + _extra;
}
